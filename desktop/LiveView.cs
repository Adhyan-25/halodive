using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Halodive
{
sealed partial class Desktop
{
    Target liveTarget;
    string liveVendor, liveModel;
    int generation;
    bool looking;
    string draftWords, draftFrame, draftLabels;
    long draftStarted;
    Process vision;
    Task<string> draft;
    bool triedLocalPreview;
    int nextPreview;
    bool refinedClause;
    WindowFeed windowFeed;
    bool nativeWatching;

    void ResetWindowFeed()
    {
        if (windowFeed != null) windowFeed.Invalidate(true);
        windowFeed = null;
        if (closing || nativeWatching || !LiveFor(liveTarget) || RealtimeEnabled) return;
        windowFeed = new WindowFeed(liveTarget, clock);
        windowFeed.Tick(true);
        if (autoPointer || mode == "Drive") PointerRequest.Warm(liveTarget);
    }
    long nextLocalWarm;
    string warmModelId;
    CancellationTokenSource localWarm;

    async void WarmLocalModel()
    {
        if (localWarm != null || !LiveFor(liveTarget) || RealtimeEnabled ||
            (liveVendor != "Ollama" && liveVendor != "OpenRouter")) return;
        string selected = liveVendor == "Ollama" ? liveModel : prefs.LocalVision;
        var model = LocalVisionCatalog.All.FirstOrDefault(m => m.Id == selected);
        if (model == null && liveVendor == "OpenRouter") model = LocalVisionCatalog.All[0];
        if (model == null || (model.Id == warmModelId && clock.ElapsedMilliseconds < nextLocalWarm)) return;
        var warm = localWarm = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            await Task.Run(() => model.Preload(warm.Token));
            if (localWarm != warm) return;
            warmModelId = model.Id;
            nextLocalWarm = clock.ElapsedMilliseconds + 240000;
        }
        catch (Exception)
        {
            // A missing or busy Ollama must never block recognition or dispatch.
            if (localWarm != warm) return;
            warmModelId = model.Id;
            nextLocalWarm = clock.ElapsedMilliseconds + 30000;
        }
        finally
        {
            if (localWarm == warm)
            {
                localWarm = null;
                if (LiveFor(liveTarget)) WarmQuickModel(true);
            }
            warm.Dispose();
        }
    }

    // Start the helper on voiced audio. No image or text is sent until we
    // recognize a plausible screen task for the approved window.
    void WarmVision()
    {
        if (vision != null || !LiveFor(spokenTarget)) return;
        var start = new ProcessStartInfo(Path.Combine(root, "python.exe"), "-IBu glance.py") {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        try
        {
            vision = Process.Start(start);
            vision.BeginErrorReadLine();
        }
        catch (Exception) { ClearDraft(); }
    }

    // On longer utterances, local Whisper can supply an early transcript
    // when the Windows recognizer has not offered a usable partial.
    async void LocalPreview(Microphone source)
    {
        if (triedLocalPreview || !LiveFor(spokenTarget) || !Microphone.Installed ||
            source.PhraseBlocks < nextPreview || source.QuietBlocks >= 2) return;
        triedLocalPreview = true;
        nextPreview = source.PhraseBlocks + (source.PhraseBlocks < 75 ? 12 : 18);
        int id = generation, through = source.VoiceEnd;
        try
        {
            using (var clip = source.Snapshot())
            {
                string words = await Task.Run(() => DecodeSpeech(clip,true));
                if (id == generation && talking && source == mic && !cancelSpeech)
                    HearPartial(words, true, through);
            }
        }
        catch (Exception) { } // Full recognition still runs on the complete clip.
        finally { if (source == mic) triedLocalPreview = false; }
    }

    bool LiveFor(Target target)
    {
        return handsFree && target != null && target == liveTarget && ActionMode &&
               prefs.Vendor == liveVendor && prefs.Model == liveModel;
    }

    void ToggleLive(Target target, bool fromMic = false)
    {
        if (liveConsentPending) return;
        if (liveTarget != null) { Stop(); return; }
        if (handsFree || process != null || talking || finishingVoice || Get<ScrollViewer>("Options").Visibility == Visibility.Visible) return;
        if (!ActionMode)
        {
            BeginListening();
            if (fromMic && w.IsVisible) Compact();
            Notify(ModeLabel + " · Listening without sending input. Esc twice to stop.");
            return;
        }
        if (prefs.Vendor == "Offline" || String.IsNullOrWhiteSpace(prefs.Model) ||
            (NeedsKey(prefs.Vendor) && String.IsNullOrEmpty(apiKey)))
        {
            Show();
            Settings(true);
            Status("Choose a vision model for Live view.");
            return;
        }
        if (target == null || target.Handle == 0) target = recentWindow;
        try
        {
            if (target == null) throw new InvalidOperationException();
            target.Validate();
            if (target.Pid == Process.GetCurrentProcess().Id) throw new InvalidOperationException();
        }
        catch (Exception)
        {
            Show();
            Refresh();
            Status("Select an open window before starting Live view.");
            return;
        }
        if (Remote(prefs.Vendor) || (!fromMic && !FullAccess))
        {
            string recipient = prefs.Vendor, model = prefs.Model;
            bool realtime = RealtimeEnabled, fullAccess = FullAccess;
            if (!ConfirmLiveConsent(recipient, realtime, Remote(recipient), recipient == "OpenRouter", fullAccess, ConsentWindowLabel(target.App, target.Title)))
                return;
            // The modal pumps messages; verify the same route and original window before sharing.
            if (closing || liveTarget != null || handsFree || process != null || talking || finishingVoice ||
                Get<ScrollViewer>("Options").Visibility == Visibility.Visible || FullAccess != fullAccess ||
                prefs.Vendor != recipient || prefs.Model != model || RealtimeEnabled != realtime)
                return;
            try { target.Validate(); }
            catch (Exception)
            {
                Refresh();
                Status("The selected window changed. Select it again before sharing.");
                return;
            }
        }
        if (!ActionMode) return;
        liveTarget = target;
        targets.IsEnabled = Btn("Refresh").IsEnabled = false;
        liveModel = prefs.Model;
        liveVendor = prefs.Vendor;
        Btn("Live").Content = "End Live";
        BeginListening();
        WarmWorker();
        if (w.IsVisible) Compact();
        if (RealtimeEnabled) { BeginStream(); return; }
        ResetWindowFeed();
        Status("Live view · " + target.App);
        Notify("Live view · " + liveVendor + (autoPointer ? " · Auto cursor" : mode == "Drive" ? " · Drive" : " · Until stopped") +
            "\n" + target.Title + "\nFollows voice launches · Esc twice to stop", 4);
    }

    void ClearDraft()
    {
        pointerPreview = null;
        pointerTarget = null;
        pointerWords = null;
        generation++;
        labelTask = null;
        labelTarget = null;
        labelChange = null;
        looking = false;
        draftWords = draftFrame = draftLabels = draftMode = null;
        draft = null;
        var old = vision;
        vision = null;
        if (old == null) return;
        try { if (!old.HasExited) old.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        old.Dispose();
    }

    static string NormalizeSpeech(string text)
    {
        return Regex.Replace(text.Trim().TrimEnd('.', '?', '!'), @"\s+", " ");
    }

    // Refresh an incomplete draft once while Whisper finalizes the transcript.
    // Only the final, verified transcript and frame can authorize using it.
    void RefineDraft(string words)
    {
        if (!LiveFor(spokenTarget) || !finishingVoice || cancelSpeech || prefixTask != null || refinedClause) return;
        words = VoiceSteps(words)[0];
        if (pointerPreview != null && pointerTarget == spokenTarget &&
            String.Equals(NormalizeSpeech(words), pointerWords, StringComparison.OrdinalIgnoreCase)) return;
        if (draftWords != null && String.Equals(NormalizeSpeech(words), draftWords, StringComparison.Ordinal)) return;
        ClearDraft();
        LookAhead(words);
    }

    string draftMode;

    async void LookAhead(string partial)
    {
        string words = NormalizeSpeech(partial);
        bool pointer = PreparePointer(words);
        if (pointer)
        {
            // A local match needs no external inference. Only speculate on a
            // miss after the same phrase settles, never run the proposal here.
            var pending = pointerPreview;
            if ((!finishingVoice && (!heardReliably || !repeatedPartial)) || process != null ||
                words.Split(' ').Length < 3 || liveVendor == "Offline" || liveVendor == "ChatGPT") return;
            if (pending != null)
            {
                if (!String.Equals(pointerWords,words,StringComparison.OrdinalIgnoreCase) ||
                    await pending != null || pointerPreview != pending || process != null) return;
            }
            else if (!Regex.IsMatch(words, @"^(drag|adjust|toggle|change|turn|set)\b", RegexOptions.IgnoreCase) ||
                     Regex.IsMatch(words, @"^drag from (the )?(left|right|top|bottom|center|centre|middle)\b", RegexOptions.IgnoreCase))
                return;
        }
        if (talking && LiveFor(spokenTarget)) PrepareLabels(spokenTarget,partial);
        if (liveVendor == "ChatGPT" || looking || !LiveFor(spokenTarget) || (!talking && !finishingVoice) ||
            (prefixTask != null && (prefixTask.Status != TaskStatus.RanToCompletion || !prefixTask.Result))) return;
        // A leading fragment such as "what is the" is neither a complete
        // question nor evidence that the screen is needed.
        if (QuestionStart.IsMatch(words) && UnfinishedQuestion.IsMatch(words)) return;
        if (words.Split(' ').Length < 3 ||
            Regex.IsMatch(words, @"^(?:(?:please|can you|could you|hey halodive|halodive) )*(open|type|launch|start|switch|scroll|page|press|stop|end session)\b", RegexOptions.IgnoreCase))
            return;
        if (!pointer && !Regex.IsMatch(words, @"^(what|where|how|who|which|when|why|tell me|describe|summari[sz]e|explain|read|identify|compare|translate|list|show me|is there|does this)\b",
                           RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            PreparePlanner(true);
            return;
        }
        looking = true;
        WarmLocalModel();
        int id = generation;
        var target = liveTarget;
        try
        {
            var feed = windowFeed;
            if (feed == null || feed.Window != target) return;
            var capture = feed.Read();
            if (await Task.WhenAny(capture, Task.Delay(2200)) != capture) return;
            string frame = await capture;
            if (frame == null) return;
            var watch = feed.Changed;
            // While speech continues, let the browser text lookup overlap capture.
            // Final dispatch never waits for accessibility data.
            if (liveVendor == "Ollama" && labelTarget == target && labelTask != null &&
                !labelTask.IsCompleted && CanReadLabels(target, words))
                await Task.WhenAny(labelTask, Task.Delay(250));
            if (id != generation || feed != windowFeed || watch.IsCompleted || !LiveFor(target) ||
                (!talking && !finishingVoice) || cancelSpeech) return;
            target.Validate();
            WarmVision();
            if (vision == null) return;
            var previous = historyHandle == target.Handle && historyStarted == target.Started &&
                historyModel == prefs.Vendor + "/" + prefs.Model ? history.ToArray() : new string[0];
            draftLabels = liveVendor == "Ollama" ? LocalLabels(target, words) : "";
            draftMode = pointer ? "Drive" : mode;
            var line = json.Serialize(new { provider = liveVendor, language = prefs.Language, model = liveModel, endpoint = prefs.Endpoint, key = apiKey,
                  text = words, mode = draftMode, live = true, image = draftLabels.Length == 0 ? frame : "",
                localLabels = draftLabels, history = previous,
                quickQuestions = QuickReady });
            draftFrame = frame;
            draftWords = words;
            draftStarted = clock.ElapsedMilliseconds;
            draft = ReadDraft(vision, line);
            Status("Looking at " + target.App + "…");
            Notify("Looking at " + target.App + "…", 2);
        }
        catch (Exception) { if (id == generation) ClearDraft(); }
        finally
        {
            if (id == generation && draft == null) looking = false;
        }
    }

    static async Task<string> ReadDraft(Process p, string line)
    {
        try
        {
            var writer = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false));
            await writer.WriteLineAsync(line);
            await writer.FlushAsync();
            var response = await p.StandardOutput.ReadLineAsync();
            return response == "null" ? null : response;
        }
        catch (Exception) { return null; }
    }

    async Task<string> TakeDraft(Target target, string text, string frame, string labels)
    {
        var result = draft;
        if (result == null || !LiveFor(target) || draftFrame != frame ||
            !String.Equals(NormalizeSpeech(text), draftWords, StringComparison.Ordinal)) return null;
        bool local = liveVendor == "Ollama";
        if (local && draftLabels != labels) return null;
        Status("Checking the first step…");
        // An identical local request would queue behind the same model. Keep
        // its original Live view deadline instead of restarting after 12 s.
        var feed = windowFeed;
        if (feed == null || feed.Window != target) return null;
        int wait = local ? (int)Math.Max(0L, 60000L - (clock.ElapsedMilliseconds - draftStarted))
                         : liveVendor == "OpenRouter" ? 900 : 12000;
        var changed = feed.Changed;
        var timeout = Task.Delay(wait);
        var finished = await Task.WhenAny(result, changed, timeout);
        if (result != draft || feed != windowFeed || !LiveFor(target) || changed.IsCompleted) return null;
        if (finished == timeout && local)
            throw new TimeoutException("Local vision timed out. Try a smaller model in Settings.");
        if (finished != result) return null;
        target.Validate();
        return await result;
    }
}
}
