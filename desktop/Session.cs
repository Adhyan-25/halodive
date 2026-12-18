using System;
using System.Speech.Synthesis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Halodive
{
sealed partial class Desktop
{
    bool handsFree;
    long resumeAt, nextLiveCheck;
    bool boundPhrase;
    bool followFirstApp;
    readonly Queue<Tuple<long, Task<string>>> pendingVoice = new Queue<Tuple<long, Task<string>>>();

    void CompletePhrase()
    {
        if (handsFree && !mic.NeedsRotation)
            mic.AdvancePhrase();
        else
        {
            mic.Dispose();
            mic = null;
        }
    }

    void DiscardPendingVoice()
    {
        pendingVoice.Clear();
        if (mic != null && !talking)
        {
            mic.Dispose();
            mic = null;
        }
    }

    string DecodePending(Stream clip)
    {
        using (clip)
        try
        {
            var match = ReadSpeech(clip);
            if (match != null && match.Grammar == scrollPhrases &&
                match.Confidence >= (String.Equals(match.Text, "press enter", StringComparison.OrdinalIgnoreCase) ? 0.55 : 0.70))
                return match.Text;
            clip.Position = 0;
            return Dictate(clip);
        }
        catch (Exception) { return ""; }
    }

    static bool IsVoiceStop(string text)
    {
        return Regex.IsMatch(text.Trim(), @"^(?:stop listening|end session|stop)[.!?]*$", RegexOptions.IgnoreCase);
    }

    async void QueueVoice(long now, Task<string> transcript)
    {
        pendingVoice.Enqueue(Tuple.Create(now, transcript));
        // Cancellation must not wait behind the planner or an app launch.
        var words = await transcript;
        if (handsFree && pendingVoice.Any(item => item.Item2 == transcript) && IsVoiceStop(words))
        {
            Stop();
            Status("Listening ended");
        }
    }

    // Keep the same waveIn stream running. Capture and recognize locally,
    // then bind each result only after the previous task has settled.
    void BufferVoice(long now)
    {
        if (talking || VoicePlaying) return;
        if (mic == null)
        {
            if (now < resumeAt || stopped || closing) return;
            try { mic = new Microphone(prefs.Input); }
            catch (Exception ex) { VoiceError(ex); }
            return;
        }
        if (mic.PhraseEnded)
        {
            if (!FullAccess && pendingVoice.Count >= 3)
            {
                Stop();
                Notify("Too many pending commands. Listening stopped.");
                return;
            }
            try
            {
                var clip = mic.Snapshot();
                CompletePhrase();
                Status("Heard next command");
                QueueVoice(now, Task.Run(() => DecodePending(clip)));
            }
            catch (Exception ex) { VoiceError(ex); }
        }
        else if (mic.NeedsRotation)
        {
            mic.Dispose();
            mic = null;
        }
    }

    void ToggleMic()
    {
        if (handsFree)
        {
            Stop();
            if (w.IsVisible) Compact();
            Status("Listening ended");
            Notify("Microphone off", 2);
            return;
        }
        if (talking || finishingVoice || process != null) return;
        var target = targets.SelectedItem as Target;
        if (target == null || target.Handle == 0)
            target = w.IsVisible ? recentWindow : Native.Foreground();
        if (!ActionMode || (prefs.Vendor != "Offline" && target != null && target.Handle != 0))
        {
            ToggleLive(target, true);
            return;
        }
        followFirstApp = prefs.Vendor != "Offline" && !Remote(prefs.Vendor) && ActionMode &&
            (!NeedsKey(prefs.Vendor) || !String.IsNullOrEmpty(apiKey));
        BeginListening();
        Compact();
        Notify(followFirstApp ? "Listening · Live view will follow the next spoken app launch" :
            "Voice only · No window shared. Esc twice to stop.", 3);
    }

    void ToggleSession()
    {
        if (handsFree)
        {
            Stop();
            Status("Listening ended");
            return;
        }
        if (process != null || finishingVoice || talking || Get<Grid>("Home").Visibility != Visibility.Visible)
            return;
        if (ActionMode && !FullAccess && MessageBox.Show(Owner,
                            "Listen on this microphone until you stop? Nearby speech can launch supported " +
                            "apps, navigate browsers, fill addresses or dictate in Notepad immediately.\n\nSay " +
                            "“stop listening”, click End voice, or press Esc twice.",
                            "Hands-free voice", MessageBoxButton.YesNo, MessageBoxImage.Question,
                            MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        BeginListening();
    }

    void BeginListening()
    {
        handsFree = true;
        Get<RadioButton>("FullAccess").IsEnabled = false;
        if (liveTarget == null || !RealtimeEnabled || liveVendor == "ChatGPT") WarmSpeech();
        if (liveTarget != null) WarmLocalModel();
        WarmQuickModel();
        Btn("Talk").Content = "\uE71A";
        Btn("Talk").ToolTip = "Stop listening";
        System.Windows.Automation.AutomationProperties.SetName(Btn("Talk"), "Stop listening");
        Btn("Talk").Background = Brushes.Firebrick;
        Btn("Talk").Foreground = Brushes.White;
        Btn("Session").Visibility = liveTarget == null ? Visibility.Visible : Visibility.Collapsed;
        resumeAt = 0;
        Btn("Session").Content = "End voice";
        Btn("Session").SetResourceReference(Control.ForegroundProperty, "Error");
        Btn("Live").IsEnabled = liveTarget != null;
        tray.Text = "Halodive · Hands-free enabled";
        w.Title = "Halodive · Hands-free enabled";
        Status(ActionMode ? "Hands-free on" : ModeLabel + " · No input will be sent");
    }

    void EndSession()
    {
        if (quickWarm != null)
        {
            quickWarm.Cancel();
            quickWarm = null;
        }
        if (localWarm != null)
        {
            localWarm.Cancel();
            localWarm = null;
        }
        Get<RadioButton>("FullAccess").IsEnabled = process == null;
        CloseStream();
        var oldDecoder = decoder;
        decoder = null;
        if (oldDecoder != null) oldDecoder.Dispose();
        ActionHalo.Clear();
        DropWorker();
        CloseIntentWorker();
        approvedApps.Clear();
        taskReply = null;
        DiscardPendingVoice();
        followFirstApp = false;
        browserFollowup = null;
        filledAddress = null;
        if (!handsFree)
            return;
        ClearDraft();
        liveTarget = null;
        ResetWindowFeed();
        targets.IsEnabled = Btn("Refresh").IsEnabled = process == null;
        Btn("Live").Content = ActionMode ? "Live view" : ModeLabel + " session";
        Btn("Live").IsEnabled = process == null;
        handsFree = false;
        Btn("Talk").Content = "\uE720";
        Btn("Talk").ToolTip = "Start Live view with the selected or active window";
        System.Windows.Automation.AutomationProperties.SetName(Btn("Talk"), "Start listening");
        Btn("Talk").SetResourceReference(Control.BackgroundProperty, "Ink");
        Btn("Talk").SetResourceReference(Control.ForegroundProperty, "Page");
        Btn("Session").Visibility = Visibility.Visible;
        UpdateOrb();
        Btn("Session").Content = "Voice only";
        Btn("Session").ClearValue(Control.BackgroundProperty);
        Btn("Session").ClearValue(Control.ForegroundProperty);
        tray.Text = "Halodive";
        w.Title = "Halodive";
    }

    void SessionTick()
    {
        if (process != null && DriveInterrupted()) return;
        if (!handsFree)
            return;
        long now = clock.ElapsedMilliseconds;
        if ((!w.IsVisible && (orb == null || !orb.IsVisible)))
        {
            Stop();
            Status("Listening ended");
            return;
        }
        if (liveTarget != null && now >= nextLiveCheck)
        {
            nextLiveCheck = now + 750;
            try { liveTarget.Validate(); }
            catch (Exception) { Stop(); Notify("Shared window closed. Live view ended."); return; }
        }
        if (stream != null) { StreamTick(stream,now); return; }
        if (windowFeed != null && LiveFor(windowFeed.Window))
            windowFeed.Tick(process != null || finishingVoice || looking || (mic != null && mic.HasVoice));
        if (process != null || finishingVoice || pendingVoice.Count > 0)
        {
            BufferVoice(now);
            if (!handsFree || process != null || finishingVoice || pendingVoice.Count == 0) return;
            var next = pendingVoice.Peek();
            if (now - next.Item1 > 15000)
            {
                DiscardPendingVoice();
                Notify("Follow-up expired. Please repeat it.");
                return;
            }
            if (!next.Item2.IsCompleted) return;
            pendingVoice.Dequeue();
            var selected = targets.SelectedItem as Target;
            spokenTarget = liveTarget ?? (selected != null && selected.Handle != 0 ? selected : recentWindow) ?? new Target();
            voicePoint = Native.Cursor();
            ResetSpokenSteps();
            cancelSpeech = false;
            Transcribe(null, next.Item2.Result);
            return;
        }
        if (talking && mic != null)
        {
            if (!boundPhrase && mic.HasVoice)
            {
                boundPhrase = true;
                if (liveTarget == null && targets.SelectedIndex == 0)
                {
                    spokenTarget = Native.Foreground() ?? recentWindow ?? new Target();
                }
                voicePoint = Native.Cursor();
            }
            if (mic.NeedsRotation || (!mic.HasVoice && now - voiceStart > 28000))
            {
                // Rotating an audio buffer does not end the shared planner.
                if (liveTarget == null) DropWorker();
                mic.Dispose();
                mic = null;
                talking = false;
                Get<ProgressBar>("Level").Visibility = Visibility.Collapsed;
            }
            return;
        }
        if (now < resumeAt || VoicePlaying)
            return;
        boundPhrase = false;
        StartVoice(false);
        if (mic != null && mic.HasVoice && !mic.PhraseEnded)
        {
            nextProbe = 0;
            lastProbe = -1;
        }
    }
}
}
