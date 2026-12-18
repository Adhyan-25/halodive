using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Halodive
{
sealed partial class Desktop
{
    readonly CheckBox realtimeChoice = new CheckBox { Content = "Stream microphone audio and window updates", Margin = new Thickness(0,4,0,8) };
    readonly CheckBox fastVoiceChoice = new CheckBox { Content = "Fast voice · uses more of your ChatGPT plan", Margin = new Thickness(0,4,0,8) };
    readonly TextBlock speedNote = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(1,4,1,8), FontSize = 12 };
    readonly TextBlock liveNote = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    static bool SupportsRealtime(string v) { return v == "ChatGPT" || v == "OpenRouter" || v == "OpenAI" || v == "Gemini"; }
    void ExplainPerformance()
    {
        string vendor = providers.SelectedItem as string;
        string model = Get<TextBox>("Model").Text.Trim();
        bool free = vendor == "OpenRouter" && (model.EndsWith(":free",StringComparison.OrdinalIgnoreCase) || model == "openrouter/free");
        speedNote.Text = vendor == "Offline" ? "Quick commands run on this PC. Screen questions need a vision model." :
            vendor == "Ollama" || vendor == "LM Studio" ?
            "Local vision can be slower. Your PC loads the model and processes each image. Larger models and limited graphics memory add delay." :
            free ? "Free OpenRouter models can be slower when demand is high. Requests can queue or hit rate limits. If available, local vision can take longer because your PC processes each image." :
            vendor == "ChatGPT" ? "Live view keeps Codex ready for follow-up actions in the same window. Startup and your plan’s usage limits can add delay." :
            "Speed depends on the model, network and server load. Large screenshots can take longer to process.";
        realtimeChoice.IsEnabled = SupportsRealtime(vendor);
        fastVoiceChoice.Visibility = vendor == "ChatGPT" ? Visibility.Visible : Visibility.Collapsed;
        if (!realtimeChoice.IsEnabled) realtimeChoice.IsChecked = false;
        string name = vendor == "OpenRouter" ? "OpenRouter · GPT Realtime 2.1 (alpha)" :
                      vendor == "Gemini" ? "Gemini 4 Live" : "OpenAI · GPT Realtime 2.1";
        liveNote.Text = vendor == "ChatGPT" ?
            "Astra uses your Codex sign-in. Fast voice can use Terra for screen questions. Speech clips, nearby voices, transcripts and window images use your ChatGPT plan." :
            realtimeChoice.IsEnabled ?
            "Paid realtime uses " + name + " even if your usual model is free. Shares microphone audio, including nearby voices, and up to " +
            (vendor == "Gemini" ? "1 changed image per second" : "4 changed images per second") +
            ". Long quiet gaps are trimmed locally. Charges may apply until stopped." :
            "Select ChatGPT, OpenRouter, OpenAI or Gemini in Models to share live audio.";
    }

    void UpdateRoute()
    {
        string v = prefs.Vendor;
        bool free = v == "OpenRouter" && !String.IsNullOrEmpty(prefs.Model) && (prefs.Model.EndsWith(":free",StringComparison.OrdinalIgnoreCase) || prefs.Model == "openrouter/free");
        bool local = v == "Ollama" || v == "LM Studio";
        Get<TextBlock>("ProviderName").Text = v == "Offline" ? "Local commands" : v;
        Get<TextBlock>("RouteName").Text = RealtimeEnabled ? (v == "ChatGPT" ? (prefs.FastVoice ? "Astra Fast" : "Astra voice") : "Paid realtime") :
            free ? "Free cloud" : local ? "Local vision" : v == "Offline" ? "On this PC" :
            v == "ChatGPT" ? "Codex CLI" : CustomServer(v) ? "Custom endpoint" : "Cloud vision";
        Get<TextBlock>("RouteHint").Text = RealtimeEnabled ?
            (v == "ChatGPT" ? "Speech clips and screenshots use your ChatGPT plan." : "Audio and screen updates can incur fees until stopped.") :
            free ? "Free requests may slow down at busy times or hit rate limits." :
            local ? "Large models can be slower on PCs with less video memory." :
            v == "Offline" ? "Choose a model to ask about your screen." :
            v == "ChatGPT" ? "Codex may take a moment to start." :
            "Speed varies with model and server load.";
        Btn("ModelSettings").ToolTip = Get<TextBlock>("RouteHint").Text + "\nOpen model settings";
    }

    sealed class Connection
    {
        internal readonly RealtimeAudio Audio = new RealtimeAudio();
        internal RealtimePreview Preview;
        internal Process Worker;
        internal StreamWriter Input;
        internal Queue<string> Queue = new Queue<string>();
        internal bool Writing, Ready, Capturing;
        internal int Seq, Turn, NextProbe, Phrase;
        internal bool Probing, PrefixSent, Previewing;
        internal int NextPreview;
        internal int CandidateEnd = -1, CandidateSound;
        internal Task<string> Candidate;
        internal bool QuestionHint;
        internal Task<string> Question;
        internal int QuestionEnd, QuestionSound;
        internal bool MutedPhrase, Recording;
        internal long NextCapture;
        internal Target FrameTarget;
        internal string Image, ActiveCall;
    }
    Connection stream;
    bool RealtimeEnabled { get { return prefs.Realtime && !prefs.LocalOnly && SupportsRealtime(prefs.Vendor); } }

    void CloseStream()
    {
        var c = stream;
        stream = null;
        if (c == null) return;
        poll.Interval = TimeSpan.FromMilliseconds(35);
        c.Preview.Cancel();
        c.Queue.Clear();
        c.Image = null;
        if (c.Worker != null)
        {
            try { if (!c.Worker.HasExited) c.Worker.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            c.Worker.Dispose();
        }
        Status("Listening ended");
    }

    void StreamFailure(Connection c)
    {
        if (stream != c) return;
        Stop();
        string why = prefs.Vendor == "ChatGPT" ?
            "ChatGPT disconnected. Check Codex sign-in, GPT-6.3 Astra audio access and plan limits. Listening stopped." :
            "Realtime disconnected. Check " + prefs.Vendor + " access, credits and connection. Listening stopped.";
        Status(why);
        Log("Error",why);
        Notify(why, 6);
    }

    async void SendStream(Connection c, object message)
    {
        if (stream != c) return;
        try
        {
            if (c.Queue.Count >= 75) { StreamFailure(c); return; }
            c.Queue.Enqueue(json.Serialize(message));
            if (c.Writing) return;
            c.Writing = true;
            while (stream == c && c.Queue.Count > 0)
                await c.Input.WriteLineAsync(c.Queue.Dequeue());
            c.Writing = false;
        }
        catch (Exception) { StreamFailure(c); }
    }

    async void BeginStream()
    {
        if (stream != null || !RealtimeEnabled || !LiveFor(liveTarget)) return;
        var c = new Connection();
        c.Preview = new RealtimePreview(w.Dispatcher, text =>
        {
            if (stream != c) return;
            try { Status(text); }
            catch (Exception) { StreamFailure(c); }
        });
        stream = c;
        try
        {
            poll.Interval = TimeSpan.FromMilliseconds(15);
            if (mic != null) mic.StartStreaming();
            else mic = new Microphone(prefs.Input);
            c.Worker = Process.Start(new ProcessStartInfo(Path.Combine(root,"python.exe"), "-IBu realtime.py") {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8 });
            c.Worker.BeginErrorReadLine();
            c.Input = new StreamWriter(c.Worker.StandardInput.BaseStream,new UTF8Encoding(false)) { AutoFlush = true };
            if (liveVendor == "ChatGPT")
                SendStream(c, new { provider = liveVendor, key = "", full = FullAccess, fast = prefs.FastVoice });
            else
                SendStream(c, new { provider = liveVendor, key = apiKey, full = FullAccess });
            Status("Connecting to " + liveVendor + " realtime…");
            while (stream == c)
            {
                string line = await c.Worker.StandardOutput.ReadLineAsync();
                if (stream != c) return;
                if (line == null) break;
                var e = json.Deserialize<Dictionary<string,object>>(line);
                string kind = (string)e["kind"];
                string text = e.ContainsKey("text") ? (string)e["text"] : "";
                if (kind == "partial")
                {
                    c.Preview.Offer(text);
                    continue;
                }
                bool cancelsActiveCall = kind == "cancel" && (string)e["id"] == c.ActiveCall;
                c.Preview.BeforeEvent(kind, cancelsActiveCall);
                if (stream != c) return;
                if (kind == "ready")
                {
                    c.Ready = true;
                    string notice = e.ContainsKey("standard") ? "Fast unavailable · using Standard" : liveVendor + " realtime";
                    Status(notice + " · audio and window shared");
                    Notify(notice + " · audio and window shared · click mic to stop", 4);
                }
                else if (kind == "stop") { Stop(); return; }
                else if (kind == "action") StreamAction(c,e);
                else if (cancelsActiveCall)
                {
                    c.ActiveCall = null;
                    CancelCurrentAction();
                }
                else if (kind == "interrupted") { Silence(); Status("Task stopped · listening"); }
                else if (kind == "heard")
                {
                    Status("Heard · " + text);
                    if ((bool)e["final"]) Log("You", text);
                }
                else if (kind == "listening")
                {
                    c.Turn = Convert.ToInt32(e["turn"]);
                    c.NextProbe = liveVendor == "ChatGPT" ? 24 : 10;
                    c.NextPreview = prefs.FastVoice ? 28 : 36;
                    c.PrefixSent = false;
                    Silence();
                    Status("Listening · " + liveVendor);
                }
                else if (kind == "reply")
                {
                    Log("Halodive",text);
                    Notify(text, 9);
                    if (prefs.Speech) SpeakReply(text);
                }
                else if (kind == "error") break;
            }
        }
        catch (Exception) { }
        StreamFailure(c);
    }

    async void StreamAction(Connection c, Dictionary<string,object> e)
    {
        string id = (string)e["id"];
        bool ok = false;
        try
        {
            var target = liveTarget;
            if (!LiveFor(target) || c.ActiveCall != null || process != null) return;
            if (e.ContainsKey("turn") && Convert.ToInt32(e["turn"]) < c.Phrase + (c.Recording && !c.MutedPhrase ? 1 : 0))
                return;
            c.ActiveCall = id;
            if (e.ContainsKey("steps"))
            {
                // Rebind after each verified app switch. Never run the next
                // clause after a rejection, stop or unexpected loss of focus.
                foreach (string words in (System.Collections.IEnumerable)e["steps"])
                {
                    ok = false;
                    if (stream != c || !LiveFor(liveTarget) || c.ActiveCall != id) return;
                    ok = await DispatchTask(liveTarget, true, words, false);
                    if (!ok) return;
                }
            }
            else if (e.ContainsKey("words"))
                ok = await DispatchTask(target, true, (string)e["words"], false);
            else
            {
                string image = c.Image;
                if (image == null || c.FrameTarget != target || Convert.ToInt32(e["seq"]) != c.Seq) return;
                ok = await DispatchCore(target,true,"Realtime action",false,false,json.Serialize(e["proposal"]),image);
            }
            c.NextCapture = 0;
        }
        catch (Exception) { ok = false; }
        finally
        {
            if (c.ActiveCall == id) c.ActiveCall = null;
            if (stream == c)
            {
                if (liveVendor == "ChatGPT" && ok && liveTarget != null)
                    SendStream(c, new { kind = "result", id, ok, app = liveTarget.App });
                else SendStream(c, new { kind = "result", id, ok });
            }
        }
    }

    void StreamTick(Connection c, long now)
    {
        try
        {
            if (!LiveFor(liveTarget)) return;
            if (mic == null) mic = new Microphone(prefs.Input);
            if (!c.Ready && liveVendor != "ChatGPT") return;
            var pcm = mic.Drain();
            if (pcm != null)
            {
                bool clips = liveVendor == "ChatGPT";
                bool voiced = mic.HasVoice;
                bool ended = mic.QuietBlocks >= 6 || mic.NeedsRotation;
                if (voiced && !c.Recording)
                {
                    c.Recording = true;
                    c.MutedPhrase = VoicePlaying;
                    c.QuestionHint = false;
                    c.Question = null;
                }
                if (VoicePlaying || c.MutedPhrase) Array.Clear(pcm,0,pcm.Length);
                string quick = null;
                // Decode a likely question during the pause. Only reuse this
                // recording if even the last soft sound still matches.
                if (clips && voiced && !c.MutedPhrase && c.QuestionHint && mic.QuietBlocks >= 2 &&
                    (c.Question == null || c.QuestionEnd != mic.VoiceEnd || c.QuestionSound != mic.LastSound) &&
                    (c.Question == null || c.Question.IsCompleted))
                {
                    c.QuestionEnd = mic.VoiceEnd;
                    c.QuestionSound = mic.LastSound;
                    var questionClip = mic.Snapshot();
                    c.Question = Task.Run(() => {
                        using (questionClip) return DecodeSpeech(questionClip);
                    });
                }
                if (clips && voiced && !c.MutedPhrase && !c.QuestionHint && Microphone.Language == "en" &&
                    mic.QuietBlocks >= 2 && mic.PhraseBlocks >= 5 && mic.PhraseBlocks <= 90)
                {
                    // Decode during the pause. A resumed word, even a soft
                    // one below the VAD threshold, invalidates this candidate.
                    if (c.CandidateEnd != mic.VoiceEnd || c.CandidateSound != mic.LastSound)
                    {
                        c.CandidateEnd = mic.VoiceEnd;
                        c.CandidateSound = mic.LastSound;
                        var clip = mic.Snapshot();
                        c.Candidate = Task.Run(() => MatchClip(clip));
                    }
                    if (c.Candidate.Status == TaskStatus.RanToCompletion)
                    {
                        quick = c.Candidate.Result;
                        if (mic.QuietBlocks >= 3 && mic.LastSound <= mic.VoiceEnd + mic.QuietBlocks - 2 &&
                            (quick == "scroll down" || quick == "scroll up"))
                            ended = true;
                    }
                }
                var question = ended && c.QuestionEnd == mic.VoiceEnd && c.QuestionSound == mic.LastSound
                    ? c.Question : null;
                var packet = clips ? pcm : c.Audio.Forward(pcm, voiced && !c.MutedPhrase);
                if (packet != null) SendStream(c, new { kind = "audio", pcm = Convert.ToBase64String(packet),
                    speaking = voiced && !c.MutedPhrase, ended, app = liveTarget.App,
                    questionPending = question != null && String.IsNullOrEmpty(quick),
                    recentScroll = RecentScroll(), verifying = ended && c.Candidate != null && !c.Candidate.IsCompleted,
                    confirmed = clips && voiced && ended && !c.MutedPhrase ? quick : null });
                if (voiced && ended)
                {
                    // While replies are audible, only a local stop request
                    // can interrupt. Never send speaker echo as a command.
                    if (c.MutedPhrase && mic.PhraseBlocks >= 5 && mic.PhraseBlocks <= 60 &&
                        Microphone.Language == "en")
                        CheckSpokenStop(c,mic.Snapshot());
                    if (clips && !c.MutedPhrase)
                    {
                        c.Phrase++;
                        if (String.IsNullOrEmpty(quick) && mic.PhraseBlocks >= 5)
                            VerifyClip(c, mic.Snapshot(), c.Phrase, question ?? (c.CandidateEnd == mic.VoiceEnd &&
                                c.CandidateSound == mic.LastSound ? c.Candidate : null));
                    }
                    c.Candidate = null;
                    c.CandidateEnd = -1;
                    c.MutedPhrase = false;
                    c.Recording = false;
                    mic.AdvancePhrase();
                }
            }
            if (mic != null && mic.NeedsRotation) { mic.Dispose(); mic = null; }
            else if (mic != null && mic.HasVoice)
            {
                if (c.Turn > 0 && !c.PrefixSent && !c.MutedPhrase && !VoicePlaying && Microphone.Language == "en" &&
                         (liveVendor != "ChatGPT" || c.Turn == c.Phrase + 1))
                {
                    if (!c.QuestionHint && !c.Probing && mic.QuietBlocks == 0 && mic.PhraseBlocks >= c.NextProbe && mic.PhraseBlocks <= 90)
                        ProbeStream(c,mic,c.Turn);
                    if (liveVendor == "ChatGPT" && !c.Previewing && !c.QuestionHint && Microphone.Installed &&
                        mic.PhraseBlocks >= c.NextPreview && mic.PhraseBlocks <= 120)
                        PreviewClip(c,mic,c.Turn);
                }
            }
            if (!c.Capturing && now >= c.NextCapture && stream == c)
                StreamFrame(c, liveTarget, now);
        }
        catch (Exception ex) { VoiceError(ex); }
    }

    async void CheckSpokenStop(Connection c, MemoryStream clip)
    {
        try
        {
            string words = await Task.Run(() => MatchClip(clip));
            if (stream != c || words == null) return;
            if (words == "stop listening" || words == "end session") Stop();
            else if (words == "stop" || words == "cancel task" || words == "cancel" ||
                     words == "cancel that" || words == "never mind")
            {
                Silence();
                if (liveVendor == "ChatGPT")
                    SendStream(c,new {kind="recognized", turn=c.Phrase, text="cancel task"});
                else CancelCurrentAction();
            }
        }
        catch (Exception) { } // Esc twice and the mic button remain available.
    }

    bool RecentScroll()
    {
        return scroll != null && liveTarget != null && scrollWindow == liveTarget.Handle && scrollMode == mode &&
            clock.Elapsed.TotalSeconds - scroll[0] <= 15;
    }

    string MatchClip(MemoryStream clip)
    {
        using (clip)
        {
            var match = ReadSpeech(clip);
            if (match == null || match.Confidence < .78) return null;
            if (match.Grammar == scrollPhrases) return match.Text;
            if (match.Grammar == chainGrammar && Chain.Match(match.Text).Groups[3].Success)
                return match.Text;
            return null;
        }
    }

    // A generated spoken tool must match independent local recognition.
    async void VerifyClip(Connection c, MemoryStream clip, int turn, Task<string> prior)
    {
        using (clip)
        try
        {
            string words = prior != null ? await prior : null;
            if (String.IsNullOrWhiteSpace(words) && Microphone.Installed)
                words = await Task.Run(() => DecodeSpeech(clip));
            if (stream == c && !String.IsNullOrWhiteSpace(words))
                SendStream(c,new {kind="recognized", turn, text=words, app=liveTarget.App, recentScroll=RecentScroll(),
                    exactTarget=(autoPointer || mode == "Drive") && PointerRequest.Parse(words) != null});
        }
        catch (Exception) { } // No confirmation means no spoken-tool dispatch.
    }

    async void PreviewClip(Connection c, Microphone input, int turn)
    {
        c.Previewing = true;
        c.NextPreview = input.PhraseBlocks + 13;
        try
        {
            using (var clip = input.Snapshot())
            {
                var text = await Task.Run(() => DecodeSpeech(clip,true));
                if (stream != c || turn != c.Turn || turn != c.Phrase + 1 || c.PrefixSent ||
                    mic != input || !LiveFor(liveTarget) || String.IsNullOrWhiteSpace(text)) return;
                if (prefs.FastVoice && System.Text.RegularExpressions.Regex.IsMatch(text,
                    @"^\s*(?:please\s+)?(?:what|which|why|where|when|who|how|tell me|explain|summarize|compare|describe)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    c.QuestionHint = true;
                    SendStream(c,new {kind="reading", turn});
                    return;
                }
                var clauses = VoiceSteps(text);
                if (clauses.Length < 2 || !EarlyAction.IsMatch(clauses[0])) return;
                c.PrefixSent = true;
                SendStream(c,new {kind="partial", turn, text});
            }
        }
        catch (Exception) { }
        finally { c.Previewing = false; }
    }

    // Some providers only emit a transcript after the end of the turn. Recognize
    // an explicit clause boundary locally in parallel with the audio stream.
    async void ProbeStream(Connection c, Microphone input, int turn)
    {
        c.Probing = true;
        c.NextProbe = input.PhraseBlocks + 5;
        try
        {
            using (var clip = input.Snapshot())
            {
                var match = await Task.Run(() => ReadSpeech(clip));
                if (stream != c || turn != c.Turn || c.PrefixSent || mic != input || match == null ||
                    (liveVendor == "ChatGPT" && turn != c.Phrase + 1) ||
                    match.Confidence < .76 || !LiveFor(liveTarget)) return;
                string[] clauses = VoiceSteps(match.Text);
                if (clauses.Length < 2 || !EarlyAction.IsMatch(clauses[0])) return;
                c.PrefixSent = true;
                SendStream(c,new {kind="partial", turn, text=match.Text});
            }
        }
        catch (Exception) { } // Cloud recognition continues independently.
        finally { c.Probing = false; }
    }

    async void StreamFrame(Connection c, Target target, long now)
    {
        c.Capturing = true;
        c.NextCapture = now + (liveVendor == "Gemini" ? 1000 : 250);
        try
        {
            var frame = await Frame(target,0,0);
            if (stream != c || !LiveFor(target) || (target == c.FrameTarget && c.Image == frame)) return;
            target.Validate();
            c.FrameTarget = target;
            c.Image = frame;
            SendStream(c,new { kind = "frame", image = frame, ms = now, seq = ++c.Seq });
        }
        catch (Exception) { if (stream == c && target == liveTarget) StreamFailure(c); }
        finally { c.Capturing = false; }
    }
}
}
