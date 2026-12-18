using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Linq;
using System.Text.RegularExpressions;
using System.Speech.Recognition;
using System.Threading.Tasks;

namespace Halodive
{
sealed partial class Desktop
{
    readonly object speechLock = new object();
    int nextProbe, lastProbe;
    string liveMode, lastCandidate;
    bool probing;
    Grammar chainGrammar, launchGrammar;
    Task<bool> prefixTask;
    readonly List<string> sentSteps = new List<string>();
    string prefixAnswer;
    string[] heardSteps;
    int heardThrough;
    bool heardReliably;
    Process intentWorker;
    bool judging;
    string lastPartial;
    int lastPartialAt, reliableSince = -1;
    bool repeatedPartial;
    enum Evidence { None, Consistent, Pause, Boundary }
    Evidence judged;

    void ResetSpokenSteps()
    {
        ResetAnswerTurn();
        prefixTask = null;
        sentSteps.Clear();
        prefixAnswer = null;
        heardSteps = null;
        heardThrough = -1;
        heardReliably = repeatedPartial = false;
        reliableSince = -1;
        judged = Evidence.None;
        lastPartial = null;
    }

    bool MatchesSentSteps(string[] steps)
    {
        if (steps.Length < sentSteps.Count) return false;
        for (int i = 0; i < sentSteps.Count; i++)
            if (!String.Equals(sentSteps[i], NormalizeSpeech(steps[i]), StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    void StartIntentWorker()
    {
        if (intentWorker != null || !LiveFor(spokenTarget)) return;
        try
        {
            intentWorker = Process.Start(new ProcessStartInfo(Path.Combine(root, "python.exe"), "-IBu intent.py") {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            });
            intentWorker.BeginErrorReadLine();
        }
        catch (Exception) { CloseIntentWorker(); }
    }

    void CloseIntentWorker()
    {
        var p = intentWorker;
        intentWorker = null;
        if (p == null) return;
        try { p.StandardInput.Close(); }
        catch (IOException) { }
        p.Dispose();
    }

    async void JudgePartial(string words, bool boundary)
    {
        if (judging || !talking || !LiveFor(spokenTarget) || mic == null || process != null ||
            (prefixTask != null && (prefixTask.Status != TaskStatus.RanToCompletion || !prefixTask.Result)) ||
            (!FullAccess && heardSteps.Length > 8) ||
            words.Split(' ').Length < (boundary ? 3 : 4) || EarlyAction.IsMatch(words) ||
            Regex.IsMatch(words, @"^(?:open|launch|start|switch|go to|type|press|scroll|page|stop|end session)\b",
                          RegexOptions.IgnoreCase)) return;
        bool stable = heardReliably && repeatedPartial && mic.PhraseBlocks - lastPartialAt >= 3 &&
                      mic.QuietBlocks >= 2 && mic.VoiceEnd == heardThrough;
        // Two matching, reliable decodes covering different amounts of speech
        // may start a self-contained screen lookup before the first pause.
        bool consistent = heardReliably && reliableSince >= 0 && heardThrough - reliableSince >= 6;
        var evidence = boundary && heardReliably ? Evidence.Boundary : stable ? Evidence.Pause :
                       consistent ? Evidence.Consistent : Evidence.None;
        if (evidence <= judged) return;
        var p = intentWorker;
        if (p == null) return;
        int token = generation;
        var source = mic;
        var target = spokenTarget;
        int index = sentSteps.Count;
        int end = mic.VoiceEnd;
        judging = true;
        judged = evidence;
        try
        {
            var message = Encoding.UTF8.GetBytes(json.Serialize(new { text = words, boundary, stable, consistent }) + "\n");
            await p.StandardInput.BaseStream.WriteAsync(message, 0, message.Length);
            await p.StandardInput.BaseStream.FlushAsync();
            var result = await p.StandardOutput.ReadLineAsync();
            if (result != "ready" || intentWorker != p || !talking || cancelSpeech || closing ||
                process != null || source != mic || token != generation || index != sentSteps.Count ||
                !LiveFor(target) || spokenTarget != target || heardSteps == null ||
                !MatchesSentSteps(heardSteps) || heardSteps.Length <= index ||
                !String.Equals(NormalizeSpeech(heardSteps[index]), words, StringComparison.OrdinalIgnoreCase) ||
                !heardReliably || (boundary && heardSteps.Length <= index + 1) ||
                (evidence == Evidence.Pause && mic.VoiceEnd != end) ||
                (evidence == Evidence.Consistent && (reliableSince < 0 || heardThrough - reliableSince < 6))) return;
            StartPrefix(words);
        }
        catch (Exception) { if (intentWorker == p) CloseIntentWorker(); }
        finally
        {
            judging = false;
            // A newer clause may have arrived while the local judge was busy.
            if (heardSteps != null && process == null && (judged == Evidence.None ||
                (!boundary && heardSteps.Length > sentSteps.Count + 1))) ConsiderNextStep();
        }
    }
    Microphone decodingSource;
    int decodingEnd, decodingSound;
    Task<string> earlyTranscript;

    void StartEarlyTranscript(Microphone source)
    {
        if (!handsFree || !Microphone.Installed || source.QuietBlocks < 2 ||
            source.PhraseBlocks < 22 || (earlyTranscript != null &&
            (!earlyTranscript.IsCompleted || (decodingEnd == source.VoiceEnd && decodingSound == source.LastSound)))) return;
        var wave = source.Snapshot();
        decodingSource = source;
        decodingEnd = source.VoiceEnd;
        decodingSound = source.LastSound;
        earlyTranscript = Task.Run(() =>
        {
            using (wave)
            try { return DecodeSpeech(wave); }
            catch (Exception) { return ""; }
        });
    }

    // A separator needs an actual command after it. Quoted text and free-form
    // dictation remain intact, including when a partial is revised.
    static readonly System.Text.RegularExpressions.Regex Chain =
        new System.Text.RegularExpressions.Regex(
            @"^(scroll (?:down|up)|open (?:Google Chrome|Chrome|Edge|Firefox|Notepad|Calculator)) and then (scroll|page)(?: (down|up))?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    static readonly Regex Boundary = new Regex(
        @"[,.!?]?\s+(?:and then|then)[, ]+\s*(?=(?:open|launch|switch to|go to|visit|type|press|scroll|page|next tab|previous tab|zoom in|zoom out|search|find|show|read|summari[sz]e|explain|describe|check|tell|what|where|how|compare|write|(?:right |double )?click|drag|hover|move the (?:cursor|mouse|pointer)|select|locate|filter|sort|highlight|translate|identify|list|navigate|which|who|when|why|is there|does this|stop listening|end session)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex EarlyAction = new Regex(
        @"^(?:scroll (?:down|up)|(?:next|previous) tab|zoom (?:in|out)|(?:open|launch|switch to) (?:Google Chrome|Chrome|Edge|Firefox|Notepad|Calculator|File Explorer|Paint|Word|Excel|PowerPoint|VS Code|Brave|Opera|VLC))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static string[] VoiceSteps(string words)
    {
        // Quoted phrases and free-form dictation remain literal. A domain
        // followed by a separate "then press enter" is a browser command.
        if (words.IndexOfAny(new[] { '"', '“', '”' }) >= 0) return new[] { words };
        var steps = new System.Collections.Generic.List<string>();
        while (true)
        {
            var split = Boundary.Match(words);
            if (!split.Success) break;
            var head = words.Substring(0, split.Index).Trim();
            if (Regex.IsMatch(head, @"^(?:please )?(?:type|write|dictate|say)\b", RegexOptions.IgnoreCase) &&
                !Regex.IsMatch(head, @"^type [a-z0-9-]+(?:(?:\.| dot )[a-z0-9-]+)+$", RegexOptions.IgnoreCase))
                break;
            steps.Add(head);
            words = words.Substring(split.Index + split.Length);
        }
        steps.Add(words);
        return steps.ToArray();
    }

    // Both recognizers return full hypotheses. Never append partial text to
    // another result or allow a slower decode to roll the same phrase back.
    void HearPartial(string words, bool reliable, int through)
    {
        if (!talking || cancelSpeech || closing || mic == null || String.IsNullOrWhiteSpace(words) ||
            through < heardThrough || (through == heardThrough && heardReliably && !reliable)) return;
        var steps = VoiceSteps(words.Trim());
        int index = sentSteps.Count;
        heardSteps = steps;
        heardThrough = through;
        heardReliably = reliable;
        if (!MatchesSentSteps(steps) || steps.Length <= index)
        {
            lastPartial = null;
            repeatedPartial = false;
            reliableSince = -1;
            judged = Evidence.None;
            return;
        }
        string current = NormalizeSpeech(steps[index]);
        if (String.Equals(current, lastPartial, StringComparison.OrdinalIgnoreCase))
        {
            repeatedPartial = true;
        }
        else
        {
            lastPartial = current;
            lastPartialAt = mic.PhraseBlocks;
            repeatedPartial = false;
            reliableSince = -1;
            judged = Evidence.None;
        }
        if (!reliable) reliableSince = -1;
        else if (reliableSince < 0) reliableSince = through;
        ConsiderNextStep();
    }

    void ConsiderNextStep()
    {
        if (!ActionMode || !talking || closing || cancelSpeech || mic == null || process != null ||
            mode != liveMode || heardSteps == null || !MatchesSentSteps(heardSteps) ||
            (prefixTask != null && (prefixTask.Status != TaskStatus.RanToCompletion || !prefixTask.Result))) return;
        int index = sentSteps.Count;
        if (index >= heardSteps.Length || (index > 0 && !LiveFor(spokenTarget)) ||
            (!FullAccess && heardSteps.Length > 8)) return;
        bool boundary = heardSteps.Length > index + 1;
        var words = NormalizeSpeech(heardSteps[index]);
        if (handsFree && heardReliably && boundary && EarlyAction.IsMatch(words))
        {
            ClearDraft();
            StartPrefix(words);
            return;
        }
        if (!LiveFor(spokenTarget)) return;
        if (boundary && draftWords != null && !refinedClause &&
            !String.Equals(words, draftWords, StringComparison.OrdinalIgnoreCase))
        {
            refinedClause = true;
            ClearDraft();
        }
        PrepareAnswer(words);
        LookAhead(words);
        JudgePartial(words, boundary);
    }

    async void StartPrefix(string command)
    {
        if (process != null || !talking || cancelSpeech || closing) return;
        if (sentSteps.Count > 0 && taskReply != null) prefixAnswer = taskReply;
        sentSteps.Add(NormalizeSpeech(command));
        lastPartial = null;
        repeatedPartial = refinedClause = false;
        reliableSince = -1;
        judged = Evidence.None;
        var running = prefixTask = DispatchTask(spokenTarget, true, command, true);
        if (!await running || prefixTask != running || !talking || cancelSpeech || closing) return;
        // Speech may have moved ahead while the previous action was running.
        // Rebind only after FollowWindow and the normal dispatch checks finish.
        ConsiderNextStep();
    }


    // The private client waits for a turn on stdin. No transcript, frame,
    // history or credential is needed to prepare its local connection.
    bool plannerReady;
    void PreparePlanner(bool interactive = false)
    {
        if ((liveTarget != null && !interactive) || standby == null || plannerReady || mode != "Background" ||
            prefs.Vendor == "Offline" || RealtimeEnabled)
            return;
        try
        {
            var input = standby.StandardInput.BaseStream;
            if (liveTarget != null)
            {
                if (!LiveFor(liveTarget)) return;
                var info = new { provider = prefs.Vendor, model = prefs.Model, endpoint = prefs.Endpoint,
                    language = prefs.Language, localVision = prefs.LocalVision, fullCommand = FullAccess,
                    autoPointer = autoPointer, hasKey = !String.IsNullOrWhiteSpace(apiKey),
                    hwnd = liveTarget.Handle, pid = liveTarget.Pid, started = liveTarget.Started, app = liveTarget.App };
                var data = Encoding.UTF8.GetBytes(json.Serialize(new { preparePlanner = info }) + "\n");
                input.Write(data,0,data.Length);
            }
            else input.WriteByte(10);
            input.Flush();
            plannerReady = true;
        }
        catch (IOException) { DropWorker(); }
    }

    // Only a recent address in the same browser permits immediate Enter.
    bool ChromeEnter(string text)
    {
        return spokenTarget != null && String.Equals(spokenTarget.App, "chrome", StringComparison.OrdinalIgnoreCase)
            && String.Equals(text, "press enter", StringComparison.OrdinalIgnoreCase);
    }

    void WarmRecognition()
    {
        lock (speechLock)
        {
            if (closing || quickSpeech != null || Microphone.Language != "en")
                return;
            try
            {
                var english = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(
                    r => r.Culture.TwoLetterISOLanguageName == "en");
                if (english == null)
                    return;
                quickSpeech = new SpeechRecognitionEngine(english);
                var phrases = new GrammarBuilder { Culture = english.Culture };
                var commands = new Choices("scroll down two pages", "scroll up two pages", "scroll down one page",
                    "scroll up one page", "scroll down", "scroll up", "page down", "page up",
                    "scroll down a bit", "scroll up a bit", "open Chrome", "open Google Chrome",
                    "open Edge", "open Firefox", "open Notepad", "open Calculator", "open File Explorer",
                    "go to Google dot com", "open Google dot com",
                    "open Chrome then go to Google dot com", "open Chrome and then go to Google dot com",
                    "press enter", "stop listening", "end session", "cancel task", "stop", "cancel", "cancel that", "never mind",
                    "again", "a little more", "another page", "keep scrolling", "scroll down a little",
                    "scroll up a little", "reload", "refresh the page", "focus the address bar",
                    "show downloads", "show browser history", "reopen last closed tab",
                    "next tab", "previous tab",
                    "zoom in", "zoom out", "new tab", "go back", "go forward", "find on page",
                    "switch to chrome", "switch to calculator", "switch to notepad", "switch to edge");
                // Recognize host labels locally. Keep ordinary dictation available
                // for other names and never autocorrect a literal typed address.
                var address = new GrammarBuilder { Culture = english.Culture };
                address.Append(new Choices("open chrome", "open google chrome", "open edge", "open firefox"), 0, 1);
                address.Append(new Choices("and then", "and", "then"), 0, 1);
                address.Append("type");
                address.Append(new Choices("google", "halo", "halodive", "vercel", "github", "youtube", "example"));
                address.Append("dot");
                address.Append(new Choices("com", "org", "net", "dev", "app", "io", "vercel", "vercel dot app"));
                address.Append(new Choices("then press enter", "and then press enter"), 0, 1);
                commands.Add(address);
                // This incomplete grammar is used only to start the first app.
                // Never finalize, type or submit from it.
                var launch = new GrammarBuilder { Culture = english.Culture };
                launch.Append(new Choices("scroll down", "scroll up", "open Chrome", "open Google Chrome", "open Firefox",
                                          "open Edge", "open Notepad", "open Calculator"));
                launch.Append(new Choices("then", "and then"));
                launch.Append(new Choices("type", "search", "find", "read", "summarize", "show", "press", "open", "go to"));
                launchGrammar = new Grammar(launch);
                quickSpeech.LoadGrammar(launchGrammar);
                phrases.Append(commands);
                scrollPhrases = new Grammar(phrases);
                var chain = new GrammarBuilder { Culture = english.Culture };
                chain.Append(new Choices("scroll up", "scroll down", "open Chrome", "open Google Chrome",
                                         "open Edge", "open Firefox", "open Notepad", "open Calculator"));
                chain.Append("and then");
                chain.Append(new Choices("scroll", "page"));
                chain.Append(new Choices("up", "down"), 0, 1);
                chainGrammar = new Grammar(chain);
                quickSpeech.LoadGrammar(chainGrammar);
                quickSpeech.LoadGrammar(scrollPhrases);
                // Competing dictation keeps ordinary speech from being forced into commands.
                quickSpeech.LoadGrammar(new DictationGrammar());
                // Pay the first recognizer initialization cost during
                // startup. Silence cannot dispatch a command or open a mic.
                using (var silence = new MemoryStream(new byte[16000]))
                {
                    quickSpeech.SetInputToAudioStream(silence, new System.Speech.AudioFormat.SpeechAudioFormatInfo(
                        16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen,
                        System.Speech.AudioFormat.AudioChannel.Mono));
                    try { quickSpeech.Recognize(TimeSpan.FromMilliseconds(200)); }
                    finally { quickSpeech.SetInputToNull(); }
                }
            }
            catch (Exception) { CloseRecognition(); }
        }
    }

    void CloseRecognition()
    {
        lock (speechLock)
        {
            if (quickSpeech != null)
                quickSpeech.Dispose();
            quickSpeech = null;
        }
    }

    RecognitionResult ReadSpeech(Stream audio)
    {
        lock (speechLock)
        {
            if (Microphone.Language != "en") return null;
            WarmRecognition();
            if (quickSpeech == null)
                return null;
            try
            {
                quickSpeech.SetInputToWaveStream(audio);
                var result = quickSpeech.Recognize();
                quickSpeech.SetInputToNull();
                return result;
            }
            catch (Exception)
            {
                CloseRecognition();
                return null;
            }
        }
    }

    // Run local shortcuts directly. Send longer, stable partials to the
    // same addressed-to-agent and intent-complete checks as the voice pipeline.
    // For standalone commands, new speech invalidates a pending quiet match.
    async void CheckSpeech()
    {
        WarmWorker();
        var source = mic;
        StartEarlyTranscript(source);
        if (handsFree && source.PhraseBlocks >= 8 && process == null) WarmQuickModel();
        if (LiveFor(spokenTarget))
        {
            StartIntentWorker();
            if (process == null && source.PhraseBlocks >= 8 && !looking) WarmVision();
            LocalPreview(source);
        }
        if (source.PhraseBlocks > (liveTarget != null ? 275 : 80))
        {
            PreparePlanner();
            return;
        }
        int end = source.VoiceEnd;
        int sound = source.LastSound;
        int sessionGeneration = generation;
        bool firstQuiet = source.QuietBlocks == 1;
        bool paused = source.QuietBlocks >= 2;
        if (paused && repeatedPartial && judged < Evidence.Pause && !judging && heardThrough == end &&
            process == null && lastPartial != null && heardSteps.Length == sentSteps.Count + 1)
            JudgePartial(lastPartial, false);
        if (probing || mode != liveMode || !ActionMode ||
            source.PhraseBlocks < 8 || (paused ? lastProbe == end :
                source.PhraseBlocks < nextProbe && !(firstQuiet && source.PhraseBlocks + 2 >= nextProbe)))
            return;
        nextProbe = source.PhraseBlocks + (source.PhraseBlocks >= 16 && source.PhraseBlocks < 42 ? 3 : 6);
        if (paused)
            lastProbe = end;
        probing = true;
        try
        {
            RecognitionResult result;
            using (var audio = source.Snapshot())
                result = await Task.Run(() => ReadSpeech(audio));
            if (closing || cancelSpeech || !talking || source != mic || mode != liveMode ||
                sessionGeneration != generation || result == null)
                return;
            source.Level();
            // Decode during the first quiet block. A result can become final
            // only after the usual pause, with no new voice or soft syllable.
            bool unchanged = source.VoiceEnd == end && source.LastSound == sound;
            if ((!unchanged && paused) || clock.ElapsedMilliseconds - voiceStart > 30000)
                return;
            if (firstQuiet && unchanged && source.QuietBlocks >= 2 && result.Grammar == scrollPhrases)
                paused = true;
            if (firstQuiet && !paused) return;
            if (result.Grammar == launchGrammar)
            {
                if (handsFree && !paused && result.Confidence >= 0.76)
                    HearPartial(result.Text, true, end);
                return;
            }
            if (result.Grammar == scrollPhrases && handsFree && !paused && result.Confidence >= 0.76)
                HearPartial(result.Text, true, end);
            if (result.Grammar != chainGrammar && result.Grammar != scrollPhrases && result.Confidence >= 0.35)
                HearPartial(result.Text, result.Confidence >= 0.66, end);
            if (result.Grammar == chainGrammar)
            {
                var match = Chain.Match(result.Text);
                if (!match.Success || result.Confidence < 0.76 || (fromKey && (!Down(17) || !Down(TalkKey))))
                    return;
                if (handsFree && !paused)
                    HearPartial(result.Text, true, end);
                else if (prefixTask == null && !paused && match.Groups[1].Value.StartsWith("scroll", StringComparison.OrdinalIgnoreCase))
                    StartPrefix(match.Groups[1].Value);
                if (!paused || !match.Groups[3].Success)
                {
                    Status("Hearing “" + result.Text + "”…");
                    return;
                }
                CompletePhrase();
                Transcribe(null, result.Text);
                return;
            }
            bool repeat = lastCandidate == result.Text;
            lastCandidate = result.Grammar == scrollPhrases ? result.Text : null;
            if (!paused || result.Grammar != scrollPhrases ||
                result.Confidence < (ChromeEnter(result.Text) ? 0.55 : repeat ? 0.70 : 0.77))
            {
                if (result.Confidence >= 0.40)
                    Status("Hearing “" + result.Text + "”…");
                return;
            }
            if (fromKey && (!Down(17) || !Down(TalkKey)))
                return;
            CompletePhrase();
            Transcribe(null, result.Text);
        }
        catch (Exception)
        {
            // Keep recording. EndVoice still runs the complete audio through local recognition.
        }
        finally { probing = false; }
    }
}
}
