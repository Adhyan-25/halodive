using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.IO;
using System.Collections.Generic;
using System.Speech.Synthesis;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Halodive
{
sealed partial class Desktop
{
    Process process, standby;

    // A live session can reuse this worker. Every request still passes
    // through the normal dispatch and window checks.
    Process NewWorker()
    {
        var p = new Process();
        p.StartInfo = new ProcessStartInfo(Path.Combine(root, "python.exe"),
                                               "-IBu dive.py") { UseShellExecute = false,
                                                                 CreateNoWindow = true,
                                                                 WorkingDirectory = root,
                                                                 RedirectStandardInput = true,
                                                                 RedirectStandardOutput = true,
                                                                 RedirectStandardError = true,
                                                                 StandardOutputEncoding = Encoding.UTF8 };
        try
        {
            p.Start();
            p.BeginErrorReadLine();
            return p;
        }
        catch
        {
            p.Dispose();
            throw;
        }
    }

    void WarmWorker()
    {
        if (closing || process != null) return;
        if (standby == null)
        {
            plannerReady = false;
            try { standby = NewWorker(); }
            catch (System.ComponentModel.Win32Exception) { return; } // retry at dispatch
        }
        if (liveTarget != null) PreparePlanner(true);
    }

    void DropWorker()
    {
        if (standby == null)
            return;
        try { standby.StandardInput.Close(); }
        catch (IOException) { }
        finally
        {
            standby.Dispose();
            standby = null;
        }
    }
    double[] scroll;
    long scrollWindow;
    string scrollMode;
    bool stopped;
    readonly List<string> history = new List<string>();
    long historyHandle, historyStarted;
    string historyModel;
    int[] driveOrigin;
    IntPtr driveForeground;

    bool DriveInterrupted()
    {
        if (driveOrigin == null) return false;
        int[] now = Native.Cursor();
        if (Math.Abs(now[0] - driveOrigin[0]) <= 12 && Math.Abs(now[1] - driveOrigin[1]) <= 12 &&
            Native.GetForegroundWindow() == driveForeground) return false;
        driveOrigin = null;
        Stop();
        Log("Paused", "Mouse moved or focus changed during planning. Submit again to resume.");
        return true;
    }

    void Log(string label, string text)
    {
        if (label == "You")
        {
            activity.Insert(0, new[] { DateTime.Now.ToString("g"), text, "" });
            if (activity.Count > 60) activity.RemoveAt(activity.Count - 1);
        }
        else if (activity.Count > 0)
        {
            var entry = activity[0];
            entry[2] = (entry[2] + "\n" + text).Trim();
        }
        ShowConversation(true);
        var panel = Get<StackPanel>("Log");
        var box = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 22 };
        box.SetResourceReference(TextBlock.ForegroundProperty, label == "Error" ? "Error" : "Ink");
        System.Windows.Automation.AutomationProperties.SetName(box, label + " activity");
        if (label == "You")
        {
            box.Text = text;
            var bubble = new Border { Child = box, HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(16, 9, 16, 9), Margin = new Thickness(58, 11, 6, 10),
                CornerRadius = new CornerRadius(18) };
            bubble.SetResourceReference(Border.BackgroundProperty, "Stripe");
            panel.Children.Add(bubble);
        }
        else
        {
            box.Margin = new Thickness(6, 5, 28, 8);
            if (label != "Halodive")
            {
                var tag = new System.Windows.Documents.Run(label + "   ") {
                    FontWeight = FontWeights.SemiBold, FontSize = 12
                };
                tag.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,
                    label == "Error" ? "Error" : "Muted");
                box.Inlines.Add(tag);
            }
            box.Inlines.Add(new System.Windows.Documents.Run(text));
            panel.Children.Add(box);
        }
        if (panel.Children.Count > 80) panel.Children.RemoveAt(0);
        Get<ScrollViewer>("Feed").ScrollToEnd();
    }
    bool resettingAccess;
    void Stop()
    {
        ResetSpokenSteps();
        ClearDraft();
        DropWorker();
        EndSession();
        resettingAccess = true;
        try { Get<RadioButton>("Restricted").IsChecked = true; }
        finally { resettingAccess = false; }
        Native.ClearMark();
        Silence();
        if (talking || finishingVoice)
        {
            cancelSpeech = true;
            if (mic != null)
            {
                mic.Dispose();
                mic = null;
            }
            talking = false;
            Get<ProgressBar>("Level").Visibility = Visibility.Collapsed;
            Status("Cancelled");
        }
        CancelCurrentAction();
        if (!closing && process == null) Status("Stopped");
    }
    void CancelCurrentAction()
    {
        if (process == null)
            return;
        stopped = true;
        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (InvalidOperationException)
        {
        }
        Status("Stopped");
    }
    void Busy(bool busy)
    {
        Get<RadioButton>("FullAccess").IsEnabled = !busy && !handsFree;
        foreach (string name in new[] { "Settings", "Refresh", "Talk", "Target", "LocalSetup", "ModelSettings", "Clear" }.Concat(modes))
            Get<Control>(name).IsEnabled = !busy && !(liveTarget != null && (name == "Target" || name == "Refresh"));
        Btn("Live").IsEnabled = liveTarget != null || (!busy && !handsFree);
        if (handsFree) Btn("Talk").IsEnabled = true; // mic remains a stop button during actions
        Btn("Session").IsEnabled = handsFree || !busy;
        Get<System.Windows.Shapes.Ellipse>("Dot").Fill = busy ? new SolidColorBrush(Color.FromRgb(242, 166, 0)) : new SolidColorBrush(Color.FromRgb(31, 169, 113));
        if (!busy)
            UpdateMode();
    }
    async Task<string> Frame(Target target, int width, int height)
    {
        if (windowFeed != null && windowFeed.Window == target && LiveFor(target))
            return await windowFeed.Read(width, height, true);
        var shot = Task.Run(() => width == 0 ? Native.Snapshot(target) : Native.Capture(target, width, height));
        if (await Task.WhenAny(shot, Task.Delay(5000)) != shot)
            throw new Exception("The window did not respond.");
        return await shot;
    }

    Target browserFollowup;
    long browserDeadline;
    Target filledAddress;
    long submitBefore;

    void FollowWindow(Target next, bool live)
    {
        next.Validate();
        if (live && !LiveFor(liveTarget)) throw new Exception("Live session ended.");
        if (followFirstApp && handsFree)
        {
            live = true;
            followFirstApp = false;
            liveVendor = prefs.Vendor;
            liveModel = prefs.Model;
            Btn("Live").Content = "End Live";
            Btn("Live").IsEnabled = true;
            Btn("Session").Visibility = Visibility.Collapsed;
        }
        ClearDraft();
        if (live)
        {
            liveTarget = next;
            plannerReady = false;
            ResetWindowFeed();
            WarmLocalModel();
        }
        recentWindow = spokenTarget = next;
        history.Clear();
        historyHandle = next.Handle;
        historyStarted = next.Started;
        voicePoint = null;
        scroll = null;
        targets.SelectedIndex = 0;
        if (live && RealtimeEnabled && stream == null) BeginStream();
        if (stream != null) { stream.FrameTarget = null; stream.NextCapture = 0; }
        Log("Switched", next.App);
        UpdateOrb();
        Notify(live ? "Live view · " + liveVendor + "\n" + next.Title : next.App + " ready", 3);
    }

    string taskReply;
    bool sequenceContinues;
    readonly HashSet<string> approvedApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    Task<bool> DispatchTask(Target target, bool spoken, string requestText, bool midSpeech)
    {
        return DispatchCore(target, spoken, requestText, midSpeech, false);
    }

    // Background retains the explicit one-task override. Auto chooses the
    // route from the user's words, never text copied from a previous answer.
    static readonly System.Text.RegularExpressions.Regex MouseRequest =
        new System.Text.RegularExpressions.Regex(
            @"^\s*(?:please\s+)?use\s+(?:the\s+)?(?:mouse|cursor|pointer)\s+to\s+(?=\S)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    async Task<bool> DispatchCore(Target target, bool spoken, string requestText, bool midSpeech, bool literalReply, string realtimeAction = null, string sourceImage = null)
    {
        if (process != null || (!midSpeech && (talking || finishingVoice)))
            return false;
        if (String.IsNullOrWhiteSpace(requestText))
        {
            Status("Speak a command first.");
            Btn("Talk").Focus();
            return false;
        }
        if (target == null)
            return false;
        taskReply = null;
        if (browserFollowup != null)
        {
            if (spoken && liveTarget == null && clock.ElapsedMilliseconds < browserDeadline &&
                targets.SelectedIndex == 0 && System.Text.RegularExpressions.Regex.IsMatch(requestText,
                    @"^\s*(?:please\s+)?type\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                target = browserFollowup;
            browserFollowup = null;
        }
        Process p = null;
        bool reuse = false;
        stopped = false;
        bool complete = false, success = false;
        bool automatic = FullAccess && ActionMode;
        var initialTarget = target;
        string taskMode = mode;
        if (ActionMode && !literalReply && realtimeAction == null && MouseRequest.IsMatch(requestText))
        {
            taskMode = "Drive";
            requestText = MouseRequest.Replace(requestText, "", 1);
        }
        try
        {
            Native.ClearMark();
            string modelKey = prefs.Vendor + "/" + prefs.Model;
            if (historyHandle != target.Handle || historyStarted != target.Started || historyModel != modelKey)
                history.Clear();
            historyHandle = target.Handle;
            historyStarted = target.Started;
            historyModel = modelKey;
            bool launchRequest = System.Text.RegularExpressions.Regex.IsMatch(
                requestText,
                @"^\s*(?:(?:hey\s+halodive|halodive|please|can you|could you)[,\s]+)*(?:open|launch|start|switch " +
                @"to|go to)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (target.Handle != 0 && !launchRequest)
                target.Validate();
            bool live = spoken && LiveFor(target);
            if (realtimeAction != null && (!live || stream == null || sourceImage == null)) return false;
            if (live) PrepareLabels(target,requestText);
            if (spoken && liveTarget != null && !live)
                throw new Exception("Live view expired or the approved window changed. Start a new session.");
            bool localVoice = spoken && handsFree && !live && ActionMode;
            if (localVoice)
            {
                var explicitAI = System.Text.RegularExpressions.Regex.Match(requestText,
                    @"^\s*ask\s+halodive[,\s]+(.+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (explicitAI.Success)
                {
                    requestText = explicitAI.Groups[1].Value;
                    localVoice = false;
                }
            }
            bool followApps = spoken && handsFree && ActionMode;
            if (autoPointer && !literalReply && (realtimeAction == null
                    ? PointerRequest.NeedsCursor(requestText)
                    : IsPointerTool(realtimeAction)))
                taskMode = "Drive";
            var lookup = (taskMode == "Drive" || taskMode == "Guide" || taskMode == "Preview") && !literalReply && realtimeAction == null &&
                target.Handle != 0 ? PointerRequest.Parse(requestText) : null;
            bool addressReady = followApps && filledAddress != null && filledAddress.Handle == target.Handle &&
                filledAddress.Pid == target.Pid && filledAddress.Started == target.Started &&
                clock.ElapsedMilliseconds < submitBefore && Native.GetForegroundWindow().ToInt64() == target.Handle;
            filledAddress = null;
            bool explicitBrowserTarget = !spoken && mode == "Background" && liveTarget == null &&
                targets.SelectedIndex > 0 && ReferenceEquals(target, targets.SelectedItem);
            bool spokenBrowserTarget = spoken && !midSpeech && mode == "Background" && liveTarget == null &&
                ReferenceEquals(target, spokenTarget);
            if ((explicitBrowserTarget || spokenBrowserTarget) && launchRequest)
            {
                try { target.Validate(); }
                catch (InvalidOperationException) { explicitBrowserTarget = spokenBrowserTarget = false; }
                catch (ArgumentException) { explicitBrowserTarget = spokenBrowserTarget = false; }
                catch (System.ComponentModel.Win32Exception) { explicitBrowserTarget = spokenBrowserTarget = false; }
            }
            var req = new { text = requestText, live = live, localVoice = localVoice, followApps = followApps, fullCommand = automatic,
                            reuseWorker = followApps, realtimeAction, quickQuestions = QuickReady,
                            answerTurn = live && answerPrepared && !literalReply && realtimeAction == null ? (long?)answerTurn : null,
                            explicitBrowserTarget = explicitBrowserTarget,
                            spokenBrowserTarget = spokenBrowserTarget,
                            fastVoice = followApps, addressReady = addressReady, literalReply = literalReply,
                            history = history.ToArray(),
                            spoken = spoken,
                            provider = prefs.Vendor, language = prefs.Language, endpoint = prefs.Endpoint,
                            model = prefs.Model,
                            localVision = prefs.LocalVision,
                            key = realtimeAction != null || (midSpeech && !live) ? "" : apiKey,
                            mode = taskMode, localPointer = lookup != null, autoPointer = autoPointer,
                            pointerOp = lookup == null ? null : lookup.Kind,
                            pointerButton = lookup == null ? null : lookup.Button,
                            pointerCount = lookup == null ? 0 : lookup.Count,
                            adaptiveFrames = taskMode == "Drive",
                            hwnd = target.Handle,
                            pid = target.Pid, started = target.Started,
                            app = target.App,
                            pointer = voicePoint ?? Native.Cursor(),
                            scroll = scrollWindow == target.Handle && scrollMode == taskMode ? scroll : null,
                            now = clock.Elapsed.TotalSeconds };
            if (standby != null && standby.HasExited)
                DropWorker();
            p = standby ?? NewWorker();
            standby = null;
            process = p;
            ResetAnswerTurn();
            startedTask = clock.ElapsedMilliseconds;
            Get<TextBlock>("Section").Text = "Working";
            Btn("History").IsEnabled = false;
            if (!midSpeech) Busy(true);
            Status(taskMode == "Drive" ? "Drive · " + target.App : "Planning…");
            Log("You", requestText);
            var input = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
            var editors = launchRequest && System.Text.RegularExpressions.Regex.IsMatch(requestText,
                @"\bnote\s*pad\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? Native.OpenEditors() : null;
            await input.WriteLineAsync(json.Serialize(req));
            bool shared = live;
            string plannedFrame = sourceImage;
            while (!stopped)
            {
                var line = await p.StandardOutput.ReadLineAsync();
                if (line == null || stopped)
                    break;
                var evt = json.Deserialize<Dictionary<string, object>>(line);
                string kind = (string)evt["kind"], text = (string)evt["text"];
                if (evt.ContainsKey("haloX") && evt.ContainsKey("haloY") && !closing && !stopped)
                    ActionHalo.Show(Convert.ToInt32(evt["haloX"]),Convert.ToInt32(evt["haloY"]));
                switch (kind)
                {
                case "locate":
                    if (lookup == null || taskMode == "Background" || !ReferenceEquals(target, initialTarget) ||
                        (live && !LiveFor(target))) throw new Exception("Cursor target changed.");
                    target.Validate();
                    if (taskMode == "Drive")
                    {
                        driveOrigin = Native.Cursor();
                        driveForeground = Native.GetForegroundWindow();
                    }
                    Status("Finding the control in " + target.App + "…");
                    var match = await LocatePointer(target, requestText, lookup, (int)evt["width"], (int)evt["height"]);
                    if (stopped || closing || DriveInterrupted()) break;
                    if (live && !LiveFor(target)) { Stop(); break; }
                    target.Validate();
                    lookup = null;
                    if (match != null && match.Ambiguous)
                        throw new InvalidOperationException("Multiple matches or an unavailable control. Describe the target more precisely.");
                    if (match != null)
                    {
                        plannedFrame = match.Frame;
                        Status(match.Source + " · " + target.App);
                    }
                    await input.WriteLineAsync(json.Serialize(new { ok = true, action = match == null ? null : match.Action }));
                    break;
                case "navigate":
                    if (!live || !LiveFor(target) || target.Handle != Convert.ToInt64(evt["hwnd"]) ||
                        target.Pid != Convert.ToInt32(evt["pid"]) || target.Started != Convert.ToInt64(evt["started"]))
                        throw new Exception("Live window permission expired.");
                    target.Validate();
                    if (plannedFrame != null && await Frame(target, 0, 0) != plannedFrame)
                        throw new Exception("Window changed before navigation. Please retry.");
                    if (stopped) break;
                    if (!LiveFor(target)) { Stop(); break; }
                    target.Validate();
                    if (Down(16) || Down(17) || Down(18) || Down(91) || Down(92))
                        throw new Exception("Release modifier keys before navigating.");
                    await input.WriteLineAsync("{\"ok\":true}");
                    break;
                case "running":
                    if (!followApps) throw new Exception("A spoken app name is required.");
                    var options = Native.VisibleWindows().Where(t =>
                        String.Equals(t.App, text, StringComparison.OrdinalIgnoreCase) ||
                        t.Title.EndsWith("  ·  " + text, StringComparison.OrdinalIgnoreCase) ||
                        t.Title.EndsWith(" - " + text, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (options.Count != 1)
                        throw new Exception("No unique window matched. Select the exact window in Window & mode.");
                    var chosen = options[0];
                    string windowKey = chosen.Pid + "/" + chosen.Started + "/" + chosen.Handle;
                    if (!automatic && !approvedApps.Contains(windowKey) &&
                        MessageBox.Show(Owner, chosen.Title + (live ? "\n\nMove Live view to this window for this session?" : "\n\nSwitch here for this session?"),
                                        "Switch window", MessageBoxButton.YesNo, MessageBoxImage.Question,
                                        MessageBoxResult.No) != MessageBoxResult.Yes)
                    { Stop(); break; }
                    await Native.FocusTarget(chosen, () => stopped || closing, live || followFirstApp);
                    if (stopped || closing || !handsFree) break;
                    approvedApps.Add(windowKey);
                    FollowWindow(chosen, live);
                    await input.WriteLineAsync("{\"ok\":true}");
                    break;
                case "installed":
                    if (mode != "Background" && mode != "Drive") throw new Exception("Launch unavailable.");
                    var exePath = await Task.Run(() => InstalledApps.Find(text));
                    if (stopped || closing) break;
                    if (exePath == null)
                    {
                        await input.WriteLineAsync(json.Serialize(new { ok = true, unmatched = true }));
                        break;
                    }
                    if (!automatic && (!followApps || !approvedApps.Contains(exePath)) &&
                        MessageBox.Show(Owner, "Open " + text + (followApps ? " during this voice session?" : "?") + "\n\n" + exePath, "Installed app",
                                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    { Stop(); break; }
                    if (stopped || closing) break;
                    if (followApps) approvedApps.Add(exePath);
                    using (var installed = Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = false,
                        WorkingDirectory = Path.GetDirectoryName(exePath) }))
                    {
                        if (followApps)
                        {
                            var found = await Native.SwitchWindow(Path.GetFileNameWithoutExtension(exePath), true,
                                () => stopped || closing, installed.Id, live || followFirstApp);
                            if (stopped || closing) break;
                            FollowWindow(found, live);
                        }
                    }
                    await input.WriteLineAsync("{\"ok\":true}");
                    break;
                case "switch":
                    var next = await Native.SwitchWindow((string)evt["exe"], (bool)evt["wait"],
                        () => stopped || closing, Convert.ToInt32(evt["launchedPid"]), live || followFirstApp,
                        (bool)evt["wait"] ? editors : null);
                    if (stopped || closing)
                        break;
                    live = live && followApps;
                    FollowWindow(next, live);
                    live = followApps && LiveFor(next);
                    target = next;
                    shared = live;
                    plannedFrame = null;
                    await input.WriteLineAsync(json.Serialize(
                        new { ok = true, live = live, hwnd = target.Handle, pid = target.Pid, started = target.Started, pointer = Native.Cursor() }));
                    break;
                case "stream":
                    if (!live || !followApps || !LiveFor(target) ||
                        target.Handle != Convert.ToInt64(evt["hwnd"]) || target.Pid != Convert.ToInt32(evt["pid"]) ||
                        target.Started != Convert.ToInt64(evt["started"]))
                        throw new Exception("The Live view window changed.");
                    target.Validate();
                    ClearDraft();
                    // The native planner owns capture until this turn finishes.
                    if (stream == null)
                    {
                        nativeWatching = true;
                        ResetWindowFeed();
                    }
                    Status("Working in " + target.App);
                    await input.WriteLineAsync("{\"ok\":true}");
                    break;
                case "agent":
                    target.Validate();
                    if (!automatic && MessageBox.Show(Owner, target.Title + "\n\n" + text, "Allow background automation?",
                                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        Stop();
                        break;
                    }
                    if (!stopped)
                    {
                        target.Validate();
                        shared = true;
                        await input.WriteLineAsync("{\"ok\":true}");
                    }
                    break;
                case "frame":
                    if (!shared)
                    {
                        string q =
                            "Send screenshots of " + target.Title + " and your request to " + prefs.Vendor +
                            " for this task? Visible information may include sensitive data." +
                            (history.Count > 0 ? " Includes the last " + history.Count +
                                                     " exchanges for this window. Clear Activity to forget them."
                                               : "");
                        if (!automatic && MessageBox.Show(Owner, q, "Share this window?", MessageBoxButton.YesNo,
                                            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                        {
                            Stop();
                            break;
                        }
                        shared = true;
                    }
                    if (stopped)
                        break;
                    Status("Reading " + target.App + "…");
                    if (taskMode == "Drive" && driveOrigin == null)
                    {
                        driveOrigin = Native.Cursor();
                        driveForeground = Native.GetForegroundWindow();
                    }
                    int width = (int)evt["width"], height = (int)evt["height"];
                    var feed = live && windowFeed != null && windowFeed.Window == target ? windowFeed : null;
                    string image;
                    if (feed == null && plannedFrame != null && taskMode == "Drive")
                        image = await new WindowFeed(target, clock).AfterAction(width,height,plannedFrame);
                    else if (feed == null)
                        image = await Frame(target, width, height);
                    else if (plannedFrame == null)
                        image = await feed.Read(width, height);
                    else
                        image = await feed.AfterAction(width, height, plannedFrame);
                    if (!stopped)
                    {
                        string localLabels = live && plannedFrame == null ? LocalLabels(target, requestText) : "";
                        string proposal = null;
                        if (live && (taskMode == mode || taskMode == draftMode))
                        {
                            var pending = TakeDraft(target, requestText, image, localLabels);
                            bool waited = !pending.IsCompleted;
                            try { proposal = await pending; }
                            finally { ClearDraft(); }
                            if ((proposal != null || waited) && !stopped && LiveFor(target))
                            {
                                string current = await Frame(target, 0, 0);
                                if (image != current)
                                {
                                    proposal = null;
                                    localLabels = "";
                                    image = current;
                                }
                            }
                        }
                        if (live || taskMode == "Drive") plannedFrame = image;
                        if (stopped) break;
                        if (live && !LiveFor(target)) { Stop(); break; }
                        await input.WriteLineAsync(json.Serialize(new { ok = true, image = image, proposal = proposal,
                            localLabels = localLabels }));
                    }
                    break;
                case "launched":
                    if (live && windowFeed != null && windowFeed.Window == target) windowFeed.Invalidate();
                    history.Clear();
                    if (evt.ContainsKey("preserveTarget") && Equals(evt["preserveTarget"], true))
                    {
                        Log("Halodive", text);
                        break;
                    }
                    targets.SelectedIndex = 0;
                    if (evt.ContainsKey("chrome") && (bool)evt["chrome"])
                    {
                        recentWindow = null;
                        var chrome = await Native.SwitchWindow("chrome", true, () => stopped || closing);
                        if (stopped || closing) break;
                        chrome.Validate();
                        recentWindow = chrome;
                        spokenTarget = chrome;
                        browserFollowup = chrome;
                        browserDeadline = clock.ElapsedMilliseconds + 30000;
                        Notify("Chrome ready", 2);
                        Log("Launched", "Chrome");
                        break;
                    }
                    Notify("Opened " + text, 2);
                    Log("Launched", text);
                    break;
                case "direct":
                case "confirm":
                    if (DriveInterrupted()) break;
                    driveOrigin = null;
                    bool direct = kind == "direct";
                    if (direct && (!followApps || !handsFree || plannedFrame != null ||
                                   (live && !LiveFor(target))))
                        throw new Exception("Voice session changed. Repeat the command.");
                    Status(direct ? "Sending to " + target.App : "Waiting for approval");
                    bool launch = evt.ContainsKey("launch");
                    string title = target.Handle == 0 || launch ? "Windows" : target.Title;
                    if (target.Handle != 0 && !launch)
                        target.Validate();
                    if (!automatic && !direct && live && plannedFrame != null && LiveFor(target) && evt.ContainsKey("navX"))
                    {
                        int x = Convert.ToInt32(evt["navX"]), y = Convert.ToInt32(evt["navY"]);
                        var check = Task.Run(() => NavigationButton(target, x, y));
                        direct = await Task.WhenAny(check, Task.Delay(250)) == check && await check;
                        if (stopped || closing || !LiveFor(target)) break;
                        if (direct && (Down(16) || Down(17) || Down(18) || Down(91) || Down(92)))
                            throw new Exception("Release modifier keys before navigating.");
                    }
                    if (!automatic && !direct && MessageBox.Show(Owner, taskMode + "  ·  " + title + "\n\n" + text + "\n\nAllow this step?", "Halodive",
                                        MessageBoxButton.YesNo, MessageBoxImage.Question,
                                        MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        Stop();
                        break;
                    }
                    if (stopped)
                        break;
                    if (target.Handle != 0 && !launch)
                        target.Validate();
                    if ((live || taskMode == "Drive") && plannedFrame != null)
                    {
                        var current = await Frame(target, 0, 0);
                        if (stopped) break;
                        if (live && !LiveFor(target)) { Stop(); break; }
                        if (current != plannedFrame)
                            throw new InvalidOperationException("Window changed. Ask again to use its current contents.");
                    }
                    if ((bool)evt["focus"])
                    {
                        for (int i = 0; i < 60 && (Down(17) || Down(TalkKey)) && !stopped; i++)
                            await Task.Delay(50);
                        if (stopped)
                            break;
                        if (Down(17) || Down(TalkKey))
                            throw new Exception("Release the speech shortcut and retry.");
                        if (Native.GetForegroundWindow().ToInt64() != target.Handle)
                            await Native.FocusTarget(target, () => stopped || closing, false,
                                evt.ContainsKey("addressBar") && (bool)evt["addressBar"]);
                        target.Validate();
                        if (Native.GetForegroundWindow().ToInt64() != target.Handle)
                            throw new Exception("Windows did not grant focus. No input sent.");
                    }
                    if (!stopped)
                        await input.WriteLineAsync("{\"ok\":true}");
                    break;
                case "scroll":
                    scrollWindow = target.Handle;
                    scrollMode = taskMode;
                    scroll = new[] { clock.Elapsed.TotalSeconds, 0.0, Convert.ToDouble(evt["dy"]) };
                    break;
                case "status":
                    Status(text);
                    break;
                case "done":
                    success = complete = true;
                    reuse = evt.ContainsKey("reusable") && (bool)evt["reusable"];
                    Status(midSpeech ? "Listening…" : mode == "Preview" ? "Preview complete" : "Finished");
                    goto WorkerFinished;
                case "error":
                    if (spoken) Notify(text);
                    complete = true;
                    Status("Action unavailable");
                    Log("Error", text);
                    break;
                default:
                    driveOrigin = null;
                    if (kind == "step" && live && windowFeed != null && windowFeed.Window == target)
                        windowFeed.Invalidate();
                    if (kind == "step" && followApps && evt.ContainsKey("address") && (bool)evt["address"])
                    {
                        filledAddress = target;
                        submitBefore = clock.ElapsedMilliseconds + 15000;
                    }
                    if (kind == "point")
                        Native.Mark((int)evt["x"], (int)evt["y"], (int)evt["x2"], (int)evt["y2"], (string)evt["shape"],
                                    text);
                    if (kind == "reply") taskReply = text;
                    if (shared && (kind == "point" || kind == "reply"))
                    {
                        string turn = "Request: " + req.text + "\nAnswer: " + text;
                        history.Add(turn.Substring(0, Math.Min(turn.Length, 1500)));
                        if (history.Count > 3)
                            history.RemoveAt(0);
                    }
                    if (spoken && kind != "step" && kind != "point") Notify(kind == "preview" ? ModeLabel + " · " + text : text, 10);
                    Log(kind == "step"    ? "Sent"
                        : kind == "reply" ? "Halodive"
                                          : ModeLabel,
                        text + (kind == "step" && target.Handle != 0 ? "  ·  " + target.App : ""));
                    if (prefs.Speech && !midSpeech && kind != "step" && !sequenceContinues)
                    {
                        DiscardPendingVoice();
                        SpeakReply(text);
                    }
                    break;
                }
            }
            WorkerFinished:
            if (!complete && !stopped)
                throw new Exception("The local engine exited unexpectedly.");
        }
        catch (Exception ex)
        {
            if (!closing && !stopped)
            {
                if (spoken) Notify(ex.Message);
                Log("Error", ex.Message);
                Status("Could not finish");
            }
        }
        finally
        {
            driveOrigin = null;
            bool sameWindow = liveTarget == null || (target != null && target.Handle == liveTarget.Handle &&
                target.Pid == liveTarget.Pid && target.Started == liveTarget.Started);
            if (reuse && success && !stopped && !closing && handsFree && sameWindow && standby == null)
            {
                standby = p;
                p = null;
            }
            try
            {
                if (p != null && !p.HasExited)
                    p.Kill();
            }
            catch (InvalidOperationException)
            {
            }
            if (p != null)
                p.Dispose();
            process = null;
            if (nativeWatching)
            {
                nativeWatching = false;
                ResetWindowFeed();
            }
            Get<RadioButton>("FullAccess").IsEnabled = !handsFree;
            if (handsFree && !stopped && !closing) WarmWorker();
            Get<TextBlock>("Section").Text = "Recent tasks";
            Btn("History").IsEnabled = true;
            Get<TextBlock>("Elapsed").Text = ((clock.ElapsedMilliseconds - startedTask) / 1000.0).ToString("0.00") + " s";
            if (prefs.RememberTasks) SaveActivity();
            if (!closing) PopoverFinished(success && !stopped);
            if (!closing && !midSpeech)
            {
                Busy(false);
                UpdateOrb();
                if (stopped)
                {
                    Status("Stopped");
                    Log("Stopped", "No further actions.");
                }
            }
        }
        return success && !stopped;
    }
}
}
