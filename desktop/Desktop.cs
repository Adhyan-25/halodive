using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Web.Script.Serialization;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace Halodive
{
public class Preferences
{
    public string Vendor = "Offline", Model = "", Cipher = "";
    public string RouterCipher = "";
    public string Input = "Windows default";
    public bool Speech;
}

sealed partial class Desktop
{
    readonly Window w;
    readonly string root;
    readonly string prefsFile = Path.Combine(Native.Data, "settings.json");
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16000000 };
    readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
    readonly Dictionary<string, string> models =
        new Dictionary<string, string> { { "Offline", "" },
                                         { "Ollama", "qwen3-vl:2b" },
                                         { "LM Studio", "" },
                                         { "OpenAI", "gpt-4o-mini" },
                                         { "Gemini", "gemini-2.5-flash" },
                                         { "Anthropic", "claude-sonnet-4-5" },
                                         { "OpenRouter", "nvidia/nemotron-3.5-super-vl:free" } };
    readonly string[] modes = { "Preview", "Guide", "Background", "Drive" };
    readonly DispatcherTimer poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
    readonly Stopwatch clock = Stopwatch.StartNew();
    Preferences prefs = new Preferences();
    string apiKey = "", mode = "Preview";
    int[] voicePoint;
    Target recentWindow, spokenTarget;
    bool cancelSpeech;
    TextBox prompt;
    ComboBox targets, providers;
    Button run;
    readonly ListeningHalo listeningHalo = new ListeningHalo();
    Microphone mic;
    SpeechRecognitionEngine quickSpeech;
    Grammar scrollPhrases;
    SpeechSynthesizer speaker;
    bool talking, fromKey, escDown, closing, finishingVoice;
    long lastEscape = -2000;
    IntPtr handle;

    T Get<T>(string name)
        where T : class
    {
        return (T)w.FindName(name);
    }
    Button Btn(string name)
    {
        return Get<Button>(name);
    }
    void Status(string value)
    {
        Get<TextBlock>("Status").Text = value;
    }
    static bool Remote(string name)
    {
        return name != "Offline" && name != "Ollama" && name != "LM Studio";
    }
    void Show()
    {
        w.Show();
        w.WindowState = WindowState.Normal;
        w.Activate();
    }

    internal Desktop(Window shell, string path)
    {
        w = shell;
        root = path;
        var icon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath);
        var art =
            Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        w.Icon = art;
        Get<Image>("Logo").Source = art;
        Get<Grid>("LogoHost").Children.Add(listeningHalo);
        tray.Icon = icon;
        tray.Text = "Halodive";
        tray.MouseClick += (s, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                Show();
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Halodive", null, (s, e) => Show());
        menu.Items.Add("Stop task", null, (s, e) => Stop());
        menu.Items.Add("Quit", null, (s, e) => w.Close());
        tray.ContextMenuStrip = menu;
        Btn("Tray").Click += (s, e) =>
        {
            if (handsFree)
                Stop();
            w.Hide();
        };
        Btn("Session").Click += (s, e) => ToggleSession();
        prompt = Get<TextBox>("Prompt");
        targets = Get<ComboBox>("Target");
        providers = Get<ComboBox>("Provider");
        run = Btn("Run");
        try
        {
            prefs = json.Deserialize<Preferences>(File.ReadAllText(prefsFile));
            if (!models.ContainsKey(prefs.Vendor))
                prefs = new Preferences();
            if (!String.IsNullOrEmpty(prefs.Cipher))
                apiKey = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(prefs.Cipher), null,
                                                                         DataProtectionScope.CurrentUser));
        }
        catch
        {
            prefs = new Preferences();
        }
        Get<TextBlock>("Badge").Text = prefs.Vendor;
        providers.ItemsSource = models.Keys;
        providers.SelectionChanged += (s, e) => LoadProvider();
        Btn("Settings").Click += (s, e) => Settings(Get<Grid>("Home").IsVisible == true);
        Btn("Cancel").Click += (s, e) => Settings(false);
        Btn("Save").Click += (s, e) => Save();
        Btn("StartVoiceLab").Click += (s, e) => StartVoiceLab();
        w.IsVisibleChanged += (s, e) => { if (!w.IsVisible) EndVoiceLab(); };
        w.StateChanged += (s, e) => { if (w.WindowState == WindowState.Minimized) EndVoiceLab(); };
        foreach (string item in modes)
            Get<RadioButton>(item).Checked += (s, e) => UpdateMode();
        UpdateMode();
        prompt.TextChanged += (s, e) =>
        {
            if (!talking && !finishingVoice)
                voicePoint = null;
            Get<TextBlock>("Hint").Visibility = prompt.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        };
        prompt.PreviewKeyDown += (s, e) =>
        {
            if (handsFree && e.Key != Key.LeftCtrl && e.Key != Key.RightCtrl)
                Stop();
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (process == null && run.IsEnabled)
                    Begin();
            }
        };
        foreach (var name in new[] { "Scroll", "Notepad", "Zoom" })
            Btn(name).Click += (s, e) =>
            {
                prompt.Text = (string)((Button)s).Content;
                prompt.Focus();
                prompt.CaretIndex = prompt.Text.Length;
            };
        Btn("Clear").Click += (s, e) =>
        {
            history.Clear();
            Native.ClearMark();
            var panel = Get<StackPanel>("Log");
            while (panel.Children.Count > 1)
                panel.Children.RemoveAt(1);
            Get<StackPanel>("Examples").Visibility = Visibility.Visible;
        };
        Btn("Refresh").Click += (s, e) => Refresh();
        run.Click += (s, e) =>
        {
            if (process != null)
                Stop();
            else
                Begin();
        };
        Btn("Talk").PreviewMouseLeftButtonDown += (s, e) =>
        {
            Btn("Talk").CaptureMouse();
            StartVoice(false);
            e.Handled = true;
        };
        Btn("Talk").PreviewMouseLeftButtonUp += (s, e) =>
        {
            Btn("Talk").ReleaseMouseCapture();
            EndVoice();
            e.Handled = true;
        };
        Btn("Talk").LostMouseCapture += (s, e) =>
        {
            if (!fromKey)
                EndVoice();
        };
        w.SourceInitialized += delegate
        {
            handle = new WindowInteropHelper(w).Handle;
            HwndSource.FromHwnd(handle).AddHook(OnMessage);
            if (!Native.RegisterHotKey(handle, 21, 0x4002, 32))
                Get<TextBlock>("Keys").Text = "Button only";
            tray.Visible = true;
            poll.Start();
            Refresh();
        };
        w.Loaded += delegate
        {
            prompt.Focus();
        };
        w.Closed += delegate
        {
            closing = true;
            EndVoiceLab();
            poll.Stop();
            Native.UnregisterHotKey(handle, 21);
            Stop();
            if (mic != null)
                mic.Dispose();
            if (quickSpeech != null && !finishingVoice)
                quickSpeech.Dispose();
            if (speaker != null)
                speaker.Dispose();
            tray.Visible = false;
            tray.Dispose();
            Application.Current.Shutdown();
        };
        poll.Tick += delegate
        {
            SessionTick();
            if (!talking && !finishingVoice && process == null && !w.IsActive &&
                Native.GetForegroundWindow() != handle &&
                Native.GetForegroundWindow().ToInt64() != (recentWindow == null ? 0 : recentWindow.Handle))
                recentWindow = Native.Foreground();
            if (mic != null)
                Get<ProgressBar>("Level").Value = mic.Level();
            if (talking && ((mic != null && mic.PhraseEnded) || clock.ElapsedMilliseconds - voiceStart > 30000 ||
                            (fromKey && (!Down(32) || !Down(17)))))
                EndVoice();
            bool esc = Down(27);
            if (esc && !escDown)
            {
                long now = clock.ElapsedMilliseconds;
                if (speaker != null)
                    speaker.SpeakAsyncCancelAll();
                if (now - lastEscape < 1000)
                    Stop();
                lastEscape = now;
            }
            escDown = esc;
            SetListeningLogo(mic != null && talking);
        };
    }

    void SetListeningLogo(bool listening)
    {
        listening = listening && w.WindowState != WindowState.Minimized;
        var logo = Get<Image>("Logo");
        var visibility = listening ? Visibility.Hidden : Visibility.Visible;
        if (logo.Visibility != visibility)
            logo.Visibility = visibility;
        listeningHalo.SetListening(listening);
    }

    void Refresh()
    {
        var old = targets.SelectedItem as Target;
        var list = new List<Target> { new Target() };
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero || p.MainWindowHandle == handle ||
                        String.IsNullOrWhiteSpace(p.MainWindowTitle))
                        continue;
                    list.Add(new Target { Handle = p.MainWindowHandle.ToInt64(), Pid = p.Id, App = p.ProcessName,
                                          Title = p.ProcessName + "  ·  " + p.MainWindowTitle,
                                          Started = p.StartTime.ToFileTimeUtc() });
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
        targets.ItemsSource = list;
        targets.SelectedItem =
            list.FirstOrDefault(x => old != null && x.Handle == old.Handle && x.Started == old.Started) ?? list[0];
    }
    void UpdateMode()
    {
        mode = modes.First(m => Get<RadioButton>(m).IsChecked == true);
        run.Content = mode == "Preview" ? "Preview  ↗" : mode == "Guide" ? "Guide  ↗" : "Run  ↗";
        Get<TextBlock>("ModeHelp").Text = mode == "Preview" ? "See the next step without clicking or typing."
                                          : mode == "Guide" ? "Show where to act. You stay in control."
                                          : mode == "Drive"
                                              ? "Use the mouse and keyboard after you approve each step."
                                              : "Hold Ctrl + Space and say “scroll down”. Pause briefly to scroll.";
    }
    void Settings(bool open)
    {
        if (handsFree)
            Stop();
        if (talking || finishingVoice)
            return;
        Get<Grid>("Home").Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        Get<ScrollViewer>("Options").Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open)
        {
            Get<ComboBox>("Mic").ItemsSource = Microphone.Devices();
            Get<ComboBox>("Mic").SelectedItem = prefs.Input;
            Get<TextBlock>("VoiceHelp").Text =
                (Microphone.Installed ? "Whisper English" : "Windows speech recognition") +
                (" runs locally. A short pause or key release submits one command. Use Preview to see steps without " +
                 "acting.");
            providers.SelectedItem = prefs.Vendor;
            LoadProvider();
        }
        else
            Get<PasswordBox>("Secret").Clear();
    }
    void LoadProvider()
    {
        var v = providers.SelectedItem as string;
        if (v == null)
            return;
        bool same = v == prefs.Vendor;
        Get<TextBox>("Model").Text = same ? prefs.Model : models[v];
        Get<PasswordBox>("Secret").Password = same ? apiKey : "";
        string remembered = v == "OpenRouter" ? prefs.RouterCipher : "";
        if (!same && !String.IsNullOrEmpty(remembered))
        {
            try
            {
                Get<PasswordBox>("Secret").Password = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(remembered), null, DataProtectionScope.CurrentUser));
            }
            catch (CryptographicException)
            {
                Status("Re-enter the OpenRouter key.");
            }
        }
        Get<CheckBox>("Remember").IsChecked =
            same ? !String.IsNullOrEmpty(prefs.Cipher) : !String.IsNullOrEmpty(remembered);
        Get<CheckBox>("Speak").IsChecked = prefs.Speech;
        Get<StackPanel>("Details").Visibility = v == "Offline" ? Visibility.Collapsed : Visibility.Visible;
        Get<StackPanel>("SecretBox").Visibility = Remote(v) ? Visibility.Visible : Visibility.Collapsed;
        Get<TextBlock>("Privacy").Text =
            v == "Offline" ? "Built-in commands work without a model, screenshots or internet access."
                           : "For vision requests, Halodive shares the selected window and your task with " + v +
                                 (Remote(v) ? ". API usage may cost money."
                                            : (v == "Ollama" ? " at 127.0.0.1:11434." : " at 127.0.0.1:1234.") +
                                                  " Start the server and load a vision model first.");
    }
    void Save()
    {
        try
        {
            var v = (string)providers.SelectedItem;
            string key = Remote(v) ? Get<PasswordBox>("Secret").Password.Trim() : "";
            var p = new Preferences { Vendor = v, Model = Get<TextBox>("Model").Text.Trim(),
                                      Speech = Get<CheckBox>("Speak").IsChecked == true };
            if ((v != "Offline" && p.Model == "") || (Remote(v) && key == ""))
            {
                Status("Enter the model and required key.");
                return;
            }
            if (key != "" && Get<CheckBox>("Remember").IsChecked == true)
                p.Cipher = Convert.ToBase64String(
                    ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
            p.Input = Get<ComboBox>("Mic").SelectedItem as string ?? "Windows default";
            p.RouterCipher = v == "OpenRouter" ? "" : prefs.Vendor == "OpenRouter" ? prefs.Cipher : prefs.RouterCipher;
            File.WriteAllText(prefsFile, json.Serialize(p));
            prefs = p;
            apiKey = key;
            Get<TextBlock>("Badge").Text = v;
            Settings(false);
            Status("Saved");
        }
        catch (Exception ex)
        {
            Status(ex.Message);
        }
    }

    long voiceStart;
    static bool Down(int vk)
    {
        return (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
    }
    IntPtr OnMessage(IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled)
    {
        if (msg == 0x312 && wp.ToInt32() == 21)
        {
            handled = true;
            if (voiceLab != null) { EndVoiceLab(); return IntPtr.Zero; }
            if (handsFree)
            {
                Stop();
                return IntPtr.Zero;
            }
            if (process != null)
            {
                Stop();
                InterruptAndListen();
                return IntPtr.Zero;
            }
            StartVoice(true);
        }
        return IntPtr.Zero;
    }
    async void InterruptAndListen()
    {
        for (int i = 0; i < 40 && process != null; i++)
            await Task.Delay(25);
        if (!closing && process == null && Down(17) && Down(32))
            StartVoice(true);
    }
    void StartVoice(bool hotkey, Stream pcm = null)
    {
        if (voiceLab != null) return;
        if (talking || finishingVoice || process != null ||
            Get<ScrollViewer>("Options").Visibility == Visibility.Visible)
            return;
        if (speaker != null)
            speaker.SpeakAsyncCancelAll();
        try
        {
            fromKey = hotkey;
            cancelSpeech = false;
            spokenTarget = targets.SelectedItem as Target;
            if (spokenTarget == null || spokenTarget.Handle == 0)
                spokenTarget = Native.Foreground() ?? (w.IsActive ? recentWindow : null) ?? new Target();
            mic = pcm == null ? new Microphone(prefs.Input) : new Microphone(pcm);
            voiceStart = clock.ElapsedMilliseconds;
            voicePoint = hotkey ? Native.Cursor() : null;
            talking = true;
            run.IsEnabled = false;
            Get<ProgressBar>("Level").Visibility = Visibility.Visible;
            SetListeningLogo(true);
            Status("Listening…");
        }
        catch (Exception ex)
        {
            VoiceError(ex);
        }
    }
    void VoiceError(Exception ex)
    {
        EndSession();
        Log("Voice unavailable", ex.Message);
        Status("Check the microphone in Settings");
        talking = finishingVoice = false;
        SetListeningLogo(false);
        run.IsEnabled = true;
        Get<ProgressBar>("Level").Visibility = Visibility.Collapsed;
    }
    void EndVoice()
    {
        if (!talking || mic == null)
            return;
        try
        {
            var clip = mic.Finish();
            Transcribe(clip);
        }
        catch (Exception ex)
        {
            VoiceError(ex);
        }
        finally
        {
            mic.Dispose();
            mic = null;
        }
    }
    string RecognizeCommand(Stream audio)
    {
        // Keep free dictation in competition with the short grammar so longer
        // phrases ("scroll down two pages") don't become a one-notch match.
        if (audio.Length <= 112044 && mode == "Background")
        {
            try
            {
                if (quickSpeech == null)
                {
                    var english = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(
                        r => r.Culture.TwoLetterISOLanguageName == "en");
                    if (english != null)
                    {
                        quickSpeech = new SpeechRecognitionEngine(english);
                        var phrases = new GrammarBuilder { Culture = english.Culture };
                        phrases.Append(new Choices("scroll down", "scroll up", "page down", "page up",
                                                   "scroll down a bit", "scroll up a bit", "open Chrome",
                                                   "open Google Chrome", "open Edge", "open Firefox", "open Notepad",
                                                   "open Calculator", "open File Explorer"));
                        scrollPhrases = new Grammar(phrases);
                        quickSpeech.LoadGrammar(scrollPhrases);
                        quickSpeech.LoadGrammar(new DictationGrammar());
                    }
                }
                if (quickSpeech != null)
                {
                    quickSpeech.SetInputToWaveStream(audio);
                    var result = quickSpeech.Recognize();
                    quickSpeech.SetInputToNull();
                    if (result != null && result.Grammar == scrollPhrases && result.Confidence >= 0.70)
                        return result.Text;
                }
            }
            catch (Exception)
            {
                if (quickSpeech != null)
                    quickSpeech.Dispose();
                quickSpeech = null;
            }
            audio.Position = 0;
        }
        if (Microphone.Installed)
            return Microphone.Decode(audio);
        using (var recognizer = new SpeechRecognitionEngine(SpeechRecognitionEngine.InstalledRecognizers().First()))
        {
            recognizer.LoadGrammar(new DictationGrammar());
            recognizer.SetInputToWaveStream(audio);
            var result = recognizer.Recognize();
            return result == null ? "" : result.Text;
        }
    }
    async void Transcribe(Stream audio)
    {
        talking = false;
        finishingVoice = true;
        SetListeningLogo(false);
        Get<ProgressBar>("Level").Visibility = Visibility.Collapsed;
        Status("Transcribing locally…");
        try
        {
            using (audio)
            {
                string words = await Task.Run(() => RecognizeCommand(audio));
                if (closing || cancelSpeech)
                    return;
                if (handsFree && System.Text.RegularExpressions.Regex.IsMatch(
                                     words.Trim(), @"^(?:stop listening|end session|stop)[.!?]*$",
                                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    EndSession();
                    Status("Listening ended");
                    return;
                }
                prompt.Text = words.Trim();
                if (prompt.Text.Length == 0)
                {
                    Status("No speech detected");
                    return;
                }
                finishingVoice = false;
                run.IsEnabled = true;
                StartTask(spokenTarget, true);
            }
        }
        catch (Exception ex)
        {
            VoiceError(ex);
        }
        finally
        {
            finishingVoice = false;
            if (process == null)
                run.IsEnabled = true;
            resumeAt = clock.ElapsedMilliseconds + 450;
        }
    }
    internal async void SmokeTest(string file)
    {
        try
        {
            await Task.Delay(300);
            w.UpdateLayout();
            Render(file);
            var self = Process.GetCurrentProcess();
            var testWindow =
                new Target { Handle = handle.ToInt64(), Pid = self.Id, Started = self.StartTime.ToFileTimeUtc() };
            string frame = await Task.Run(() => Native.Capture(testWindow, 450, 510));
            if (frame.Length < 6000)
                throw new Exception("Window capture produced an empty frame.");
            var recognizer = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault();
            if (recognizer != null)
            {
                using (var probe = new SpeechRecognitionEngine(recognizer))
                {
                    probe.LoadGrammar(new DictationGrammar());
                }
            }
            File.WriteAllText(file + ".test.txt", "JPEG base64 length " + frame.Length + " / recognizer " +
                                                        (recognizer == null ? "unavailable" : recognizer.Culture.Name));
            prefs = new Preferences();
            apiKey = "";
            Get<RadioButton>("Preview").IsChecked = true;
            prompt.Text = "Scroll down";
            StartTask(new Target(), false);
            for (int i = 0; process != null && i < 150; i++)
                await Task.Delay(100);
            var output = Get<StackPanel>("Log").Children.OfType<TextBlock>().Select(
                t => String.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)));
            if (!output.Any(t => t.Contains("Scroll down 360")) || process != null)
                throw new Exception("Preview failed. " + String.Join(" / ", output));
            Settings(true);
            providers.SelectedItem = "Ollama";
            await Task.Delay(100);
            Render(file + ".settings.png");
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(Native.Data, "diagnostic.txt"), e.ToString());
            Environment.ExitCode = 1;
        }
        finally
        {
            w.Close();
        }
    }
    void Render(string file)
    {
        var render = new RenderTargetBitmap((int)w.Width, (int)w.Height, 96, 96, PixelFormats.Pbgra32);
        render.Render(w);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(render));
        using (var stream = File.Create(file)) png.Save(stream);
    }
}
}
