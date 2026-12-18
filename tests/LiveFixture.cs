using System;
using System.IO;
using System.Windows;
using System.Threading.Tasks;

partial class VoiceScroll
{
    static string fixture;
    static bool sawPartial;
    static long firstLook;

    static string FixtureRuntime(string root)
    {
        fixture = Path.Combine(Path.GetTempPath(), "halodive-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        // No network adapters or real model in this private copy.
        foreach (var f in Directory.GetFiles(root))
            if (!f.EndsWith("planner.py") && !f.EndsWith("agent.py"))
                File.Copy(f, Path.Combine(fixture, Path.GetFileName(f)));
        // Resolve the packaged voice pipeline after the isolated adapters.
        File.AppendAllText(Path.Combine(fixture,"python313._pth"),"\n"+root+"\n"+Path.Combine(root,"packages")+"\n");
        File.WriteAllText(Path.Combine(fixture,"agent.py"), @"
async def run_agent(req, ask, tell):
    assert req['model']=='mock' and not req.get('key')
    if req['text'].lower() == 'open halodivefixturecontrol':
        assert req['fullCommand']
        ask('stream', 'fixture', hwnd=req['hwnd'], pid=req['pid'], started=req['started'])
        ask('confirm', 'Select the test row', focus=False)
        tell('reply', 'new task handled')
        return
    assert req['text'].lower()=='find the first text field'
    ask('stream', 'fixture', hwnd=req['hwnd'], pid=req['pid'], started=req['started'])
    tell('reply', 'first action streamed')
");
        File.WriteAllText(Path.Combine(fixture, "planner.py"), @"
import base64, pathlib, sys
ENDPOINTS = {'Ollama': 'mock', 'OpenRouter': 'mock'}
def next_step(req, image, previous):
    assert req['model'] == 'mock' and not req.get('key')
    assert base64.b64decode(image).startswith(b'\xff\xd8')
    early = sys.argv[0].endswith('glance.py')
    pathlib.Path('look.txt' if early else 'final.txt').write_text(req['text'], encoding='utf8')
    if req['text'] == 'describe this slowly':
        import time
        time.sleep(12)
    return {'op':'done','text':'early answer' if early else 'final answer'}
");
        string rt = Path.Combine(fixture, "realtime.py");
        const string original = "    vendor = config[\"provider\"]";
        string source = File.ReadAllText(rt);
        if (!source.Contains(original)) throw new Exception("Realtime isolation hook missing");
        File.WriteAllText(rt,source.Replace(original,@"
    from halodive.live.fake import FakeLiveBackend
    from halodive.live.base import LiveEvent
    class Fixture(FakeLiveBackend):
        async def connect(self, system, tools):
            await asyncio.sleep(1.1)
            await super().connect(system, tools)
        max_fps = 8
        heard = 0
        async def send_audio(self, pcm, rate):
            assert rate == 16000 and pcm and all(b in (0, 13) for b in pcm)
            if not self.heard:
                assert len(pcm) == 32000
            self.heard += 1
            if self.frames_sent and self.heard >= 3 and not self._calls:
                self._calls = 1
                await self.q.put(LiveEvent('tool_call', call_id='only', name='act',args={'op':'press','keys':'home'}))
        async def send_tool_result(self, call_id, name, result):
            assert result['ok']
            await self.q.put(LiveEvent('transcript_out',text='realtime fixture complete'))
            await self.q.put(LiveEvent('turn_complete'))
    assert config == {'provider':'OpenRouter','key':'fixture'}
    return Fixture()
"));
        return fixture;
    }

    static async Task VerifyLive(object target, object pref)
    {
        // Exercise the exact search shown in the approval dialog without sending it online.
        File.AppendAllText(Path.Combine(fixture,"launcher.py"), @"
def app_launch(name, execute, url=None):
    assert name == 'chrome'
    if execute:
        assert url == 'https://www.google.com/search?q=Google.com'
        Path('search-ok.txt').write_text('ok')
");
        var icon = (Window)Field("orb");
        if (w.IsVisible || !icon.IsVisible || !icon.Topmost || icon.Width > 60)
            throw new Exception("Compact startup failed");
        icon.Left = -23000;
        Call("Show");
        if (!w.IsVisible || icon.IsVisible) throw new Exception("Open failed");
        w.UpdateLayout();
        var preview = Environment.GetEnvironmentVariable("HALODIVE_TEST_RENDER");
        if (!String.IsNullOrEmpty(preview)) Call("Render", preview);
        var theme = (System.Windows.Controls.Button)w.FindName("Theme");
        theme.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        w.UpdateLayout();
        if (!String.IsNullOrEmpty(preview)) Call("Render",preview+".dark.png");
        Call("OpenDirectory",false);
        w.UpdateLayout();
        if (Field("voiceLab") == null || Field("labSpeech") != null) throw new Exception("Failed to open offline directory");
        if (!String.IsNullOrEmpty(preview)) Call("Render",preview+".directory.png");
        Call("EndVoiceLab");
        theme.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Call("Settings", true);
        var quick = (System.Windows.Controls.CheckBox)Field("quickQuestions");
        if (quick.IsChecked != false || !quick.IsEnabled) throw new Exception("Quick answer default");
        quick.IsChecked = true;
        Call("Settings", false);
        Call("Settings", true);
        if (quick.IsChecked != false) throw new Exception("Cancelled setting persisted");
        Note("PASS optional quick answers start disabled and respect Cancel");
        var provider = (System.Windows.Controls.ComboBox)w.FindName("Provider");
        var model = (System.Windows.Controls.TextBox)w.FindName("Model");
        var secret = (System.Windows.Controls.PasswordBox)w.FindName("Secret");
        provider.SelectedItem = "OpenRouter";
        if (!((System.Windows.Controls.TextBlock)Field("speedNote")).Text.Contains("queue"))
            throw new Exception("Missing free tier latency note");
        w.UpdateLayout();
        if (!String.IsNullOrEmpty(preview)) Call("Render",preview+".free.png");
        Call("ShowSettingsTab", 1);
        w.UpdateLayout();
        if (!String.IsNullOrEmpty(preview)) Call("Render",preview+".paid.png");
        Call("ShowSettingsTab", 0);
        secret.Password = "test value";
        model.Text = "chatgpt:";
        Call("ResolveModelSpec");
        if ((string)provider.SelectedItem != "ChatGPT" || model.Text != "default" || secret.Password.Length != 0)
            throw new Exception("Codex must use the signed-in plan only");
        model.Text = "ollama:qwen3-vl:2b";
        Call("ResolveModelSpec");
        Call("ResolveModelSpec");
        if ((string)provider.SelectedItem != "Ollama" || model.Text != "qwen3-vl:2b")
            throw new Exception("Ollama model tag was lost");
        if (!((System.Windows.Controls.TextBlock)Field("speedNote")).Text.Contains("graphics memory"))
            throw new Exception("Missing local speed note");
        w.UpdateLayout();
        if (!String.IsNullOrEmpty(preview)) Call("Render",preview+".local.png");
        model.Text = "openai-compatible:my-model";
        Call("ResolveModelSpec");
        secret.Password = "test value";
        ((System.Windows.Controls.TextBox)Field("endpointInput")).Text = "http://127.0.0.1:9100/v1";
        if (secret.Password.Length != 0) throw new Exception("Custom endpoint reused a key");
        Call("ShowSettingsTab", 1);
        w.UpdateLayout();
        if (!String.IsNullOrEmpty(preview)) Call("Render", preview + ".voice.png");
        Call("ShowSettingsTab", 0);
        w.UpdateLayout();
        if (!String.IsNullOrEmpty(preview)) Call("Render", preview + ".models.png");
        provider.SelectedItem = "Offline";
        Call("Settings", false);
        Note("PASS vendor:model, Codex sign-in mode, Ollama tags, endpoint key isolation");
        ((System.Windows.Controls.Button)w.FindName("Talk")).RaiseEvent(
            new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (!(bool)Field("handsFree")) throw new Exception("Mic did not start");
        Call("ToggleMic");
        if ((bool)Field("handsFree")) throw new Exception("Floating mic did not stop");
        Call("ToggleMic");
        if (!(bool)Field("handsFree") || w.IsVisible) throw new Exception("Floating mic did not restart");
        if (Field("liveTarget") != null) throw new Exception("Offline mode shared the window");
        Call("ToggleMic");
        Note("PASS floating mic toggles without opening chat");
        if (w.IsVisible || !icon.IsVisible) throw new Exception("Minimize failed");
        Note("PASS compact startup, open and collapse");
        pref.GetType().GetField("Vendor").SetValue(pref,"OpenRouter");
        pref.GetType().GetField("Model").SetValue(pref,"mock");
        pref.GetType().GetField("Realtime").SetValue(pref,true);
        dt.GetField("apiKey",flags).SetValue(d,"fixture");
        var sample = new byte[32000 * 10];
        for (int n = 1; n < sample.Length; n += 2) sample[n] = 13;
        // Only the mock provider and this process's disposable WPF dialog.
        // Start replay when consent completes so the pre-session timer cannot
        // discard a prepared microphone while the modal dialog pumps events.
        var consent = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        bool consentSeen = false;
        consent.Tick += delegate {
            if (!(bool)Field("liveConsentPending")) return;
            foreach (Window dialog in Application.Current.Windows)
            {
                if (!dialog.IsVisible || dialog.Title != "Share this window?") continue;
                consent.Stop();
                if ((string)Field("apiKey") != "fixture" || (string)Field("root") != fixture)
                    throw new Exception("Unexpected fixture route");
                consentSeen = true;
                dialog.DialogResult = true;
                var fakeMic = Activator.CreateInstance(assembly.GetType("Halodive.Microphone"),flags,null,
                    new object[]{new MemoryStream(sample)}, null);
                dt.GetField("mic",flags).SetValue(d,fakeMic);
                break;
            }
        };
        consent.Start();
        try { Call("ToggleMic"); }
        finally { consent.Stop(); }
        if (!consentSeen) throw new Exception("Missing remote sharing dialog");
        for (int i=0;i<500 && Field("stream") != null && !Log().Contains("realtime fixture complete");i++)
            await Task.Delay(20);
        if (!Log().Contains("realtime fixture complete") || !Log().Contains("Press Home") ||
            Field("stream")==null || !(bool)Field("handsFree")) throw new Exception("Realtime failed " + Log());
        Call("ToggleMic");
        if (Field("stream")!=null || Field("mic")!=null) throw new Exception("Realtime stop leaked");
        Note("PASS persistent realtime PCM, window frame, gated navigation, tool result and stop");
        pref.GetType().GetField("Realtime").SetValue(pref,false);
        dt.GetField("apiKey",flags).SetValue(d,"");
        ((System.Windows.Controls.Button)w.FindName("Clear")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        pref.GetType().GetField("Vendor").SetValue(pref, "Ollama");
        pref.GetType().GetField("Model").SetValue(pref, "mock");
        Call("ToggleMic");
        if (Field("liveTarget") != target || !(bool)Field("handsFree") || w.IsVisible)
            throw new Exception("Automatic Live view did not select the fixture");
        Note("PASS one-click Live view with selected window");
        Call("ToggleMic");
        Call("Show");
        var restricted = (System.Windows.Controls.RadioButton)w.FindName("Restricted");
        var full = (System.Windows.Controls.RadioButton)w.FindName("FullAccess");
        if (restricted.IsChecked != true || full.IsChecked == true) throw new Exception("Access default");
        full.IsChecked = true;
        Call("UpdateRoute");
        var guard = RejectPrompts();
        guard.Start();
        try
        {
            if (!await (Task<bool>)Call("DispatchTask", target,false,"Open Chrome and search for Google.com",false)
                || !File.Exists(Path.Combine(fixture,"search-ok.txt")))
                throw new Exception("Mock search failed " + Log());
            Note("PASS Chrome search from screenshot without dialog (mock launch)");
        }
        finally { guard.Stop(); }
        w.UpdateLayout();
        if (!String.IsNullOrEmpty(preview)) Call("Render",preview+".full.png");
        ((System.Windows.Controls.Button)w.FindName("Talk")).RaiseEvent(
            new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (Field("liveTarget") != target || !(bool)Field("handsFree") || w.IsVisible)
            throw new Exception("Chat mic did not start Live view");
        Note("PASS chat mic enters Live view and collapses");
        dt.GetField("resumeAt", flags).SetValue(d, long.MaxValue);
        try
        {
            // A missed early frame must let the next usable partial try again.
            dt.GetField("spokenTarget",flags).SetValue(d,target);
            dt.GetField("finishingVoice",flags).SetValue(d,true);
            var activeFeed = Field("windowFeed");
            dt.GetField("windowFeed",flags).SetValue(d,null);
            Call("LookAhead", "what is the name");
            dt.GetField("windowFeed",flags).SetValue(d,activeFeed);
            if ((bool)Field("looking") || Field("draft") != null)
                throw new Exception("Missed early frame blocked future partials");
            dt.GetField("finishingVoice",flags).SetValue(d,false);
            Call("ClearDraft");
            Note("PASS missed early frame leaves preview retryable");
            await Voice("what is the name of the first field on this window");
            await Run("answer");
            if (Log().IndexOf("first field", StringComparison.OrdinalIgnoreCase) < 0)
                throw new Exception("Incomplete final dictation");
            Note("First model request " + firstLook + " ms vs speech end " + speechEnd + " ms");
            if (!sawPartial || firstLook >= speechEnd) throw new Exception("No inference during speech");
            if (w.IsVisible || !icon.IsVisible) throw new Exception("Assistant popped open");
            dt.GetField("resumeAt", flags).SetValue(d, long.MaxValue);
            // Exercise a fully matching early plan and discard on changed input.
            dt.GetField("talking",flags).SetValue(d,true);
            Call("LookAhead", "what is the name");
            for (int i=0;i<250 && Field("draft")==null;i++) await Task.Delay(10);
            dt.GetField("talking",flags).SetValue(d,false);
            var frame = (string)Field("draftFrame");
            if (frame == null) throw new Exception("Missing draft");
            if (await (Task<string>)Call("TakeDraft", target, "new command", frame, "") != null ||
                await (Task<string>)Call("TakeDraft", target, "what is the name", frame+"changed", "") != null)
                throw new Exception("Stale draft");
            var response = await (Task<string>)Call("TakeDraft", target, "what is the name?", frame, "");
            if (response == null || !response.Contains("early answer")) throw new Exception("Valid draft lost");
            Note("PASS matched draft and rejected changed request or frame");
            Call("ClearDraft");
            bool sent = await (Task<bool>)Call("DispatchTask",target,true,"press home",false);
            if (!sent || !Log().Contains("Press Home")) throw new Exception("Live navigation failed");
            Note("PASS Live navigation");
            var watchdog = RejectPrompts();
            watchdog.Start();
            try
            {
                if (!await (Task<bool>)Call("DispatchTask", target,true,"open HalodiveFixtureControl",false)
                    || !Log().Contains("new task handled") || !(bool)Field("handsFree"))
                    throw new Exception("Novel task failed " + Log());
                if (!await (Task<bool>)Call("DispatchTask",target,true,"press tab",false))
                    throw new Exception("Full access navigation failed " + Log());
                Note("PASS full access, unrecognized task fallback and continued navigation without prompts");
                dt.GetField("resumeAt", flags).SetValue(d, long.MaxValue);
                using (var samples = new MemoryStream(new byte[320000]))
                    Call("StartVoice",false,samples);
                Call("StartIntentWorker");
                Call("HearPartial", "find the first text field then press", true, 0);
                for (int i=0;i<450 && !Log().Contains("first action streamed");i++)
                    await Task.Delay(10);
                if (!(bool)Field("talking") || !Log().Contains("first action streamed"))
                    throw new Exception("Task waited for complete transcript " + Log());
                Call("CompletePhrase");
                Call("Transcribe",null,"Find the first text field then press home");
                await Run("first action streamed");
                if (Log().Split(new[] {"first action streamed"},StringSplitOptions.None).Length != 2)
                    throw new Exception("Early action repeated");
                Note("PASS free-form action dispatched during speech exactly once");
                dt.GetField("resumeAt", flags).SetValue(d, long.MaxValue);
                if ((bool)Field("talking"))
                {
                    Call("CompletePhrase");
                    dt.GetField("talking",flags).SetValue(d,false);
                }
                dt.GetField("prefixTask",flags).SetValue(d,null);
                Call("Transcribe", null, "describe the first field then press end then press home");
                await Run("Press End");
                if (!Log().Contains("Press Home") || !(bool)Field("handsFree"))
                    throw new Exception("Sequence did not finish");
                Note("PASS vision answer and two navigation steps");
                dt.GetField("resumeAt", flags).SetValue(d, long.MaxValue);
                if ((bool)Field("talking"))
                {
                    Call("CompletePhrase");
                    dt.GetField("talking",flags).SetValue(d,false);
                }
                var slow = (Task<bool>)Call("DispatchTask",target,true,"describe this slowly",false);
                for (int i=0;i<200 && !slow.IsCompleted && File.ReadAllText(Path.Combine(fixture,"final.txt")) != "describe this slowly";i++)
                    await Task.Delay(10);
                if (slow.IsCompleted) throw new Exception("Slow task missing " + Log());
                Call("QueueVoice", 0L, Task.FromResult("stop listening"));
                if (await Task.WhenAny(slow,Task.Delay(2000)) != slow || await slow || (bool)Field("handsFree"))
                    throw new Exception("Stop queued behind model");
                Note("PASS stop preempts active planner");
                if (full.IsChecked == true || restricted.IsChecked != true) throw new Exception("Stop did not reset access");
                Note("PASS stop resets access");
            }
            finally { watchdog.Stop(); }
        }
        finally
        {
            Call("Stop");
            for (int i=0;i<40;i++)
            {
                try
                {
                    using (File.Open(Path.Combine(fixture,"python.exe"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {}
                    break;
                }
                catch (IOException) { System.Threading.Thread.Sleep(50); }
                catch (UnauthorizedAccessException) { System.Threading.Thread.Sleep(50); }
            }
            foreach (var file in Directory.GetFiles(fixture))
                File.Delete(file);
            Directory.Delete(fixture);
        }
        if (Field("liveTarget") != null || Field("draft") != null || Field("vision") != null)
            throw new Exception("Stop left live state");
        Note("PASS Live view cleanup");
    }
}
