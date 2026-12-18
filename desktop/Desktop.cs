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
    public string Endpoint = "http://127.0.0.1:8000/v1";
    public string RouterCipher = "";
    public string Input = "Windows default";
    public bool Speech, CloudSpeech, Realtime, FastVoice, QuickQuestions;
    public string Language = "en";
    public string Shortcut = "Ctrl + Space";
    public bool RememberTasks, LocalOnly;
    public string LocalVision = "qwen3-vl:2b";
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
                                         { "ChatGPT", "default" },
                                         { "vLLM", "" },
                                         { "OpenAI-compatible", "" },
                                         { "OpenAI", "gpt-4o-mini" },
                                         { "Gemini", "gemini-2.5-flash" },
                                         { "Anthropic", "claude-sonnet-4-5" },
                                         { "OpenRouter", "nvidia/nemotron-3.5-super-vl:free" } };
    readonly string[] modes = { "Preview", "Guide", "Auto", "Background", "Drive" };
    readonly DispatcherTimer poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
    readonly Stopwatch clock = Stopwatch.StartNew();
    Preferences prefs = new Preferences();
    string apiKey = "", mode = "Preview";
    int[] voicePoint;
    Target recentWindow, spokenTarget;
    bool cancelSpeech;
    string voiceTranscript = "";
    ComboBox targets, providers;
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
        PopoverStatus(value);
        UpdateOrb();
    }
    readonly TextBox endpointInput = new TextBox();
    readonly StackPanel endpointGroup = new StackPanel();
    static bool CustomServer(string name) { return name == "vLLM" || name == "OpenAI-compatible"; }
    static bool NeedsKey(string name) { return Remote(name) && name != "ChatGPT" && !CustomServer(name); }
    static bool ValidEndpoint(string address)
    {
        Uri uri;
        return Uri.TryCreate(address, UriKind.Absolute, out uri) && uri.Host != "" &&
            uri.Query == "" && uri.Fragment == "" && uri.UserInfo == "" &&
            !address.Contains("@") && !address.Contains("\\") && !address.Any(Char.IsWhiteSpace) &&
            (uri.Scheme == "https" || (uri.Scheme == "http" &&
              (uri.Host == "localhost" || uri.Host == "127.0.0.1" || uri.Host == "[::1]")));
    }
    void ResolveModelSpec()
    {
        var input = Get<TextBox>("Model");
        var spec = input.Text.Trim();
        int split = spec.IndexOf(':');
        if (split <= 0) return;
        string prefix = spec.Substring(0, split).Trim().ToLowerInvariant();
        if (prefix == "codex") prefix = "chatgpt";
        var vendor = models.Keys.FirstOrDefault(name => name.Replace(" ", "").ToLowerInvariant() == prefix);
        if (vendor == null || vendor == "Offline") return; // Keep tags like qwen3-vl:2b.
        string id = spec.Substring(split + 1).Trim();
        providers.SelectedItem = vendor;
        input.Text = id == "" && vendor == "ChatGPT" ? "default" : id;
    }
    static bool Remote(string name)
    {
        return name != "Offline" && name != "Ollama" && name != "LM Studio";
    }
    internal void Show()
    {
        if (closing) return;
        foreach (Window dialog in w.OwnedWindows)
            if (dialog.IsVisible && dialog.ShowActivated)
            {
                dialog.Activate();
                return;
            }
        if (orb != null)
        {
            bubble.IsOpen = false;
            orbClick.Stop();
            orb.Hide();
        }
        w.Opacity = 1;
        w.ShowActivated = true;
        w.ShowInTaskbar = true;
        w.Show();
        w.WindowState = WindowState.Normal;
        w.Activate();
    }

    internal bool NeedsLocalSetup
    {
        get
        {
            return !File.Exists(prefsFile);
        }
    }

    internal void BeginLocalSetup()
    {
        Settings(true);
        OpenModelManager();
    }

    internal Desktop(Window shell, string path, bool showSetupOnLaunch = false)
    {
        w = shell;
        root = path;
        using (var source = Native.Resource("halo"))
        {
            var art = BitmapFrame.Create(source, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            w.Icon = art;
            Get<Image>("Logo").Source = art;
        Get<Grid>("LogoHost").Children.Add(headerListeningHalo);
        }
        tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(Desktop).Assembly.Location);
        tray.Text = "Halodive";
        tray.MouseClick += (s, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                Show();
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Halodive", null, (s, e) => Show());
        menu.Items.Add("Stop task", null, (s, e) => Stop());
        menu.Items.Add("Quit", null, (s, e) => Quit());
        tray.ContextMenuStrip = menu;
        Btn("Tray").Click += (s, e) => Compact();
        Btn("Live").Click += (s, e) => ToggleLive(targets.SelectedItem as Target);
        Btn("Session").Click += (s, e) => ToggleSession();
        targets = Get<ComboBox>("Target");
        providers = Get<ComboBox>("Provider");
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
        if (prefs.LocalOnly && Remote(prefs.Vendor)) { prefs.Vendor = "Offline"; apiKey = ""; }
        Microphone.Language = LanguageCodes.Contains(prefs.Language) && Microphone.Multilingual ? prefs.Language : "en";
        ReadActivity();
        Btn("History").Click += delegate { OpenHistory(); };
        Get<ComboBox>("Shortcut").ItemsSource = shortcuts;
        providers.ItemsSource = models.Keys;
        providers.SelectionChanged += (s, e) => LoadProvider();
        Btn("Settings").Click += (s, e) => Settings(Get<Grid>("Home").IsVisible);
        Btn("Cancel").Click += (s, e) => Settings(false);
        Btn("Save").Click += (s, e) => Save();
        Btn("StartVoiceLab").Click += (s, e) => StartVoiceLab();
        w.IsVisibleChanged += (s, e) => { if (!w.IsVisible) EndVoiceLab(); };
        w.StateChanged += (s, e) => { if (w.WindowState == WindowState.Minimized) EndVoiceLab(); };
        foreach (string item in modes)
            Get<RadioButton>(item).Checked += (s, e) => UpdateMode();
        Get<RadioButton>("Restricted").Checked += delegate {
            if (!resettingAccess && (handsFree || talking || finishingVoice || process != null)) Stop();
            UpdateMode();
            UpdateOrb();
        };
        Get<RadioButton>("FullAccess").Checked += delegate {
            UpdateMode();
            UpdateOrb();
        };
        UpdateMode();
        InitPopover();
        InitSettingsPanel();
        UpdateRoute();
        Btn("NavHome").Click += delegate { if (Get<ScrollViewer>("Options").IsVisible) Settings(false); Btn("Talk").Focus(); };
        Btn("Clear").Click += (s, e) =>
        {
            activity.Clear();
            SaveActivity();
            history.Clear();
            Native.ClearMark();
            var panel = Get<StackPanel>("Log");
            panel.Children.Clear();
            ShowConversation(false);
            Get<TextBlock>("Elapsed").Text = "";
            Btn("Talk").Focus();
            Status("Ready");
        };
        Btn("Refresh").Click += delegate {
            Refresh();
            Status("Window list refreshed · " + (targets.Items.Count - 1) + " available");
        };
        Btn("Talk").Click += (s, e) => ToggleMic();
        w.SourceInitialized += delegate
        {
            handle = new WindowInteropHelper(w).Handle;
            HwndSource.FromHwnd(handle).AddHook(OnMessage);
            RegisterTalk();
            tray.Visible = true;
            poll.Start();
            Refresh();
        };
        w.Loaded += delegate
        {
            Task.Run((Action)WarmRecognition);
            if (showSetupOnLaunch && NeedsLocalSetup)
                w.Dispatcher.BeginInvoke(new Action(BeginLocalSetup));
        };
        w.Closed += delegate
        {
            closing = true;
            EndVoiceLab();
            poll.Stop();
            fade.Stop();
            if (orb != null)
            {
                bubble.IsOpen = false;
                orb.Close();
            }
            Native.UnregisterHotKey(handle, 21);
            Stop();
            if (mic != null)
                mic.Dispose();
            Task.Run((Action)CloseRecognition);
            Silence();
            if (speaker != null)
                speaker.Dispose();
            tray.Visible = false;
            tray.Dispose();
            Application.Current.Shutdown();
        };
        poll.Tick += delegate
        {
            if (mic != null)
                Get<ProgressBar>("Level").Value = mic.Level();
            if (process != null)
                Get<TextBlock>("Elapsed").Text = TimeSpan.FromMilliseconds(clock.ElapsedMilliseconds - startedTask).ToString(@"m\:ss");
            SessionTick();
            // Match the realtime cadence during speech without polling faster at idle.
            int interval = stream != null || (mic != null && mic.HasVoice) ? 15 : 35;
            if (poll.Interval.TotalMilliseconds != interval)
                poll.Interval = TimeSpan.FromMilliseconds(interval);
            if (!talking && !finishingVoice && process == null && !w.IsActive &&
                Native.GetForegroundWindow() != handle &&
                Native.GetForegroundWindow().ToInt64() != (recentWindow == null ? 0 : recentWindow.Handle))
                recentWindow = Native.Foreground() ?? recentWindow;
            if (talking && ((mic != null && mic.PhraseEnded) || clock.ElapsedMilliseconds - voiceStart > 30000 ||
                            (fromKey && (!Down(TalkKey) || !Down(17)))))
                EndVoice();
            bool esc = Down(27);
            if (esc && !escDown)
            {
                long now = clock.ElapsedMilliseconds;
                Silence();
                if (now - lastEscape < 1000)
                    Stop();
                lastEscape = now;
            }
            escDown = esc;
            if (talking && mic != null && mic.HasVoice)
                CheckSpeech();
            UpdateListeningLogos();
        };
    }

    void Refresh()
    {
        var old = targets.SelectedItem as Target;
        var list = new List<Target> { new Target() };
        list.AddRange(Native.VisibleWindows());
        targets.ItemsSource = list;
        targets.SelectedItem =
            list.FirstOrDefault(x => old != null && x.Handle == old.Handle && x.Started == old.Started) ?? list[0];
    }
    bool FullAccess { get { return Get<RadioButton>("FullAccess").IsChecked == true; } }
    bool autoPointer;
    bool ActionMode { get { return mode == "Background" || mode == "Drive"; } }
    string ModeLabel { get { return autoPointer ? "Auto" : mode == "Preview" ? "Dry run" : mode; } }

    void UpdateMode()
    {
        string previous = autoPointer ? "Auto" : mode;
        mode = modes.First(m => Get<RadioButton>(m).IsChecked == true);
        bool changed = previous != mode;
        autoPointer = mode == "Auto";
        if (autoPointer) mode = "Background";
        // A captured phrase must never cross from a preview into a mode that sends input.
        if (changed && (handsFree || talking || finishingVoice || process != null)) Stop();
        if (changed) Native.ClearMark();
        if (liveTarget == null)
        {
            Btn("Live").Content = ActionMode ? "Live view" : ModeLabel + " session";
            Btn("Live").ToolTip = ActionMode ? "Start voice with the selected or active window" :
                "Listen without sending input. Screen questions can request a window image.";
        }
        if (changed && w.IsLoaded)
            Status(ModeLabel + " · " + (autoPointer ? "Use the cursor when needed" :
                mode == "Drive" ? "Use the foreground mouse and keyboard" :
                mode == "Background" ? "Prefer window-specific input" :
                mode == "Guide" ? "Show where to act without sending input" : "Preview steps without sending input"));
        bool direct = FullAccess && ActionMode;
        Get<Border>("AccessNotice").Visibility = direct ? Visibility.Visible : Visibility.Collapsed;
        if (direct)
            Get<TextBlock>("ModeHelp").Text = (mode == "Drive" || autoPointer ?
                "Nearby voices can control your mouse and keyboard without prompts. " :
                "Full access lets nearby voices run supported steps without prompts. ") +
                (Remote(prefs.Vendor) ? "Window content may go to " + prefs.Vendor + ". " : "") +
                "Press Esc twice to reset.";
    }
    void Settings(bool open)
    {
        if (!open && quickSetup != null) quickSetup.Cancel();
        if (handsFree)
            Stop();
        if (talking || finishingVoice)
            return;
        Btn("Live").IsEnabled = !open;
        Get<Grid>("Home").Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        Get<ScrollViewer>("Options").Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open)
        {
            pendingLocalVision = null;
            quickQuestions.IsChecked = prefs.QuickQuestions;
            languagePicker.SelectedIndex = Math.Max(0, Array.IndexOf(LanguageCodes, Microphone.Language));
            voiceOutput.SelectedIndex = prefs.CloudSpeech ? 1 : 0;
            Get<CheckBox>("Speak").IsChecked = prefs.Speech;
            Get<ComboBox>("Shortcut").SelectedIndex = ShortcutIndex;
            Get<CheckBox>("RememberTasks").IsChecked = prefs.RememberTasks;
            Get<CheckBox>("LocalOnly").IsChecked = prefs.LocalOnly;
            Get<ComboBox>("Mic").ItemsSource = Microphone.Devices();
            Get<ComboBox>("Mic").SelectedItem = prefs.Input;
            Get<TextBlock>("VoiceHelp").Text =
                (Microphone.Installed ? "Whisper" : "Windows speech recognition") +
                (" runs locally. A short pause or key release submits one command. Use Dry run to see steps without " +
                 "acting.");
            providers.SelectedItem = prefs.Vendor;
            LoadProvider();
            realtimeChoice.IsChecked = prefs.Realtime && SupportsRealtime(prefs.Vendor);
            fastVoiceChoice.IsChecked = prefs.FastVoice;
        }
        else
            Get<PasswordBox>("Secret").Clear();
        SetSettingsPanel(open);
    }
    void LoadProvider()
    {
        var v = providers.SelectedItem as string;
        if (v == null)
            return;
        bool same = v == prefs.Vendor;
        realtimeChoice.IsChecked = same && prefs.Realtime && SupportsRealtime(v);
        fastVoiceChoice.IsChecked = same && prefs.FastVoice;
        endpointGroup.Visibility = CustomServer(v) ? Visibility.Visible : Visibility.Collapsed;
        endpointInput.Text = prefs.Endpoint;
        ExplainPerformance();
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
        Get<StackPanel>("Details").Visibility = v == "Offline" ? Visibility.Collapsed : Visibility.Visible;
        Get<StackPanel>("SecretBox").Visibility = Remote(v) && v != "ChatGPT" ? Visibility.Visible : Visibility.Collapsed;
        Get<TextBlock>("Privacy").Text =
            v == "ChatGPT" ? "Uses your signed-in Codex CLI. Your task and selected window go to ChatGPT. Plan limits apply." :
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
            ResolveModelSpec();
            var v = (string)providers.SelectedItem;
            string endpoint = endpointInput.Text.Trim().TrimEnd('/');
            if (CustomServer(v) && !ValidEndpoint(endpoint))
            {
                Status("Use HTTPS or a loopback API base URL.");
                return;
            }
            string key = Remote(v) && v != "ChatGPT" ? Get<PasswordBox>("Secret").Password.Trim() : "";
            var p = new Preferences { Vendor = v, Endpoint = endpoint, Model = Get<TextBox>("Model").Text.Trim(),
                                      Language = LanguageCodes[Math.Max(0, languagePicker.SelectedIndex)],
                                      QuickQuestions = quickQuestions.IsChecked == true,
                                      Realtime = realtimeChoice.IsChecked == true && SupportsRealtime(v),
                                      FastVoice = v == "ChatGPT" && fastVoiceChoice.IsChecked == true,
                                      CloudSpeech = voiceOutput.SelectedIndex == 1 && v == "OpenAI",
                                      LocalVision = pendingLocalVision ?? prefs.LocalVision,
                                      RememberTasks = Get<CheckBox>("RememberTasks").IsChecked == true,
                                      LocalOnly = Get<CheckBox>("LocalOnly").IsChecked == true,
                                      Shortcut = shortcuts[Math.Max(0, Get<ComboBox>("Shortcut").SelectedIndex)],
                                      Speech = Get<CheckBox>("Speak").IsChecked == true };
            if (p.Language != "en" && !Microphone.Multilingual)
            {
                Status("Install multilingual Whisper first.");
                return;
            }
            if (p.Speech && voiceOutput.SelectedIndex == 1 && !p.CloudSpeech)
            {
                Status("OpenAI voice needs the OpenAI provider and API key.");
                return;
            }
            if (p.LocalOnly && Remote(v))
            {
                Status("Choose Ollama, LM Studio or Offline for local use.");
                return;
            }
            if ((v != "Offline" && p.Model == "") || (NeedsKey(v) && key == ""))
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
            Silence();
            prefs = p;
            Microphone.Language = p.Language;
            RegisterTalk();
            SaveActivity();
            apiKey = key;
            Settings(false);
            UpdateRoute();
            UpdateMode();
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
        if (!closing && process == null && Down(17) && Down(TalkKey))
            StartVoice(true);
    }
    void StartVoice(bool hotkey, Stream pcm = null)
    {
        if (voiceLab != null) return;
        if (talking || finishingVoice || process != null ||
            Get<ScrollViewer>("Options").Visibility == Visibility.Visible)
            return;
        Silence();
        try
        {
            fromKey = hotkey;
            cancelSpeech = false;
            ClearDraft();
            spokenTarget = liveTarget ?? (targets.SelectedItem as Target);
            if (spokenTarget == null || spokenTarget.Handle == 0)
                spokenTarget = Native.Foreground() ?? recentWindow ?? new Target();
            if (pcm != null)
            {
                if (mic != null) mic.Dispose();
                mic = new Microphone(pcm);
            }
            else if (mic == null) mic = new Microphone(prefs.Input);
            voiceStart = clock.ElapsedMilliseconds;
            nextProbe = 11;
            triedLocalPreview = false;
            nextPreview = 20;
            refinedClause = false;
            decodingSource = null;
            earlyTranscript = null;
            lastProbe = -1;
            liveMode = mode;
            lastCandidate = null;
            ResetSpokenSteps();
            if (LiveFor(spokenTarget)) StartIntentWorker();
            voicePoint = hotkey ? Native.Cursor() : null;
            talking = true;
            Get<ProgressBar>("Level").Visibility = Visibility.Visible;
            Status("Listening…");
        }
        catch (Exception ex)
        {
            VoiceError(ex);
        }
    }
    void VoiceError(Exception ex)
    {
        Stop();
        Notify(ex.Message);
        Log("Voice unavailable", ex.Message);
        Status("Check the microphone in Settings");
        talking = finishingVoice = false;
        Get<ProgressBar>("Level").Visibility = Visibility.Collapsed;
    }
    void EndVoice()
    {
        if (!talking || mic == null)
            return;
        try
        {
            if (decodingSource != mic || mic.VoiceEnd != decodingEnd || mic.LastSound != decodingSound)
                earlyTranscript = null;
            var clip = handsFree ? mic.Snapshot() : mic.Finish();
            CompletePhrase();
            Transcribe(clip);
        }
        catch (Exception ex)
        {
            VoiceError(ex);
        }
    }
    async Task<string> RecognizeCommand(Stream audio, bool quick)
    {
        if (quick && audio.Length <= 112044)
        {
            var candidate = await Task.Run(() => ReadSpeech(audio));
            if (candidate != null && candidate.Grammar == chainGrammar && candidate.Confidence >= 0.76 &&
                Chain.Match(candidate.Text).Groups[3].Success)
                return candidate.Text;
            if (candidate != null && candidate.Grammar == scrollPhrases &&
                candidate.Confidence >= (ChromeEnter(candidate.Text) ? 0.55 : 0.70))
                return candidate.Text;
            if (candidate != null && candidate.Grammar != chainGrammar && candidate.Grammar != scrollPhrases &&
                candidate.Confidence >= 0.45 && liveVendor == "OpenRouter" &&
                liveModel != null && liveModel.EndsWith(":free", StringComparison.OrdinalIgnoreCase))
                RefineDraft(candidate.Text);
            audio.Position = 0;
        }
        if (cancelSpeech || closing)
            return "";
        PreparePlanner();
        var pending = earlyTranscript;
        if (pending != null)
        {
            var decoded = await pending;
            if (!String.IsNullOrWhiteSpace(decoded)) return decoded;
            audio.Position = 0;
        }
        return await Task.Run(() => Dictate(audio));
    }

    string Dictate(Stream audio)
    {
        if (Microphone.Installed)
            return DecodeSpeech(audio);
        using (var recognizer = new SpeechRecognitionEngine(SpeechRecognitionEngine.InstalledRecognizers().First()))
        {
            recognizer.LoadGrammar(new DictationGrammar());
            recognizer.SetInputToWaveStream(audio);
            var result = recognizer.Recognize();
            return result == null ? "" : result.Text;
        }
    }
    async void Transcribe(Stream audio, string ready = null)
    {
        talking = false;
        finishingVoice = true;
        Get<ProgressBar>("Level").Visibility = Visibility.Collapsed;
        Status("Transcribing locally…");
        try
        {
            using (audio)
            {
                bool quick = ActionMode;
                string words = ready ?? await RecognizeCommand(audio, quick);
                if (closing || cancelSpeech)
                    return;
                if (handsFree && IsVoiceStop(words))
                {
                    Stop();
                    Status("Listening ended");
                    return;
                }
                voiceTranscript = words.Trim();
                if (voiceTranscript.Length == 0)
                {
                    Status("No speech detected");
                    return;
                }
                bool continuous = handsFree && ActionMode;
                var steps = continuous || prefixTask != null || (ActionMode && Chain.IsMatch(voiceTranscript))
                    ? VoiceSteps(voiceTranscript) : new[] { voiceTranscript };
                // When both clauses are already known, launch the browser
                // directly at the spoken public destination in one operation.
                if (continuous && prefixTask == null && steps.Length == 2 &&
                    System.Text.RegularExpressions.Regex.IsMatch(steps[0], @"^open (?:google chrome|chrome|edge|firefox)$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase) &&
                    System.Text.RegularExpressions.Regex.IsMatch(steps[1], @"^(?:go to|open|visit) google(?: dot |\.)com[.!?]*$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    steps = new[] { steps[0] + " and then go to google.com" };
                int first = 0;
                if (prefixTask != null)
                {
                    if (!await prefixTask || cancelSpeech || closing)
                        return;
                    if (mode != liveMode || !MatchesSentSteps(steps))
                    {
                        Status("Speech changed after an early action. Repeat the remaining steps.");
                        return;
                    }
                    first = sentSteps.Count;
                }
                finishingVoice = false;
                if (!FullAccess && steps.Length > 8)
                {
                    Notify("Please give up to eight steps at a time.");
                    return;
                }
                string answer = first > 0 ? taskReply ?? prefixAnswer : null;
                // Avoid feeding a spoken reply back into an unfinished phrase.
                if (first == steps.Length && prefs.Speech && taskReply != null &&
                    pendingVoice.Count == 0 && (mic == null || !mic.HasVoice))
                {
                    DiscardPendingVoice();
                    SpeakReply(taskReply);
                }
                for (int i = first; i < steps.Length; i++)
                {
                    if (closing || cancelSpeech || (continuous && !handsFree)) return;
                    sequenceContinues = i + 1 < steps.Length;
                    var task = steps[i];
                    if (continuous && IsVoiceStop(task)) { Stop(); return; }
                    // The previous answer is data, never another command. Only
                    // an explicit reference within this utterance can use it.
                    if (continuous && System.Text.RegularExpressions.Regex.IsMatch(task,
                        @"^type (?:that|the answer|the result|the summary)[.!?]*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                        && i > 0)
                    {
                        if (String.IsNullOrWhiteSpace(answer))
                        {
                            Notify("No answer to type. Please dictate the text.");
                            return;
                        }
                        task = "type " + System.Text.RegularExpressions.Regex.Replace(answer, @"\s+", " ").Trim();
                        if (!await DispatchCore(spokenTarget, true, task, false, true)) { DiscardPendingVoice(); return; }
                        answer = null;
                        continue;
                    }
                    if (!await DispatchTask(spokenTarget, true, task, false))
                    {
                        DiscardPendingVoice();
                        return;
                    }
                    if (taskReply != null) answer = taskReply;
                }
            }
        }
        catch (Exception ex)
        {
            VoiceError(ex);
        }
        finally
        {
            sequenceContinues = false;
            taskReply = null;
            ResetSpokenSteps();
            finishingVoice = false;
            ClearDraft();
            if (!handsFree) DropWorker();
            resumeAt = clock.ElapsedMilliseconds;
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
            await DispatchTask(new Target(), false, "Scroll down", false);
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
