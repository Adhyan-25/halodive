<#
.SYNOPSIS
Hands-free local voice lab. Acts only on disposable in-memory pages.
.EXAMPLE
powershell.exe -NoProfile -File .\tests\voice-sandbox.ps1
.EXAMPLE
powershell.exe -NoProfile -File .\tests\voice-sandbox.ps1 -Check
#>
param([switch]$Check)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Run this lab with Windows PowerShell (powershell.exe).'
}
Add-Type -AssemblyName System.Speech,System.Windows.Forms,System.Drawing
Add-Type -ReferencedAssemblies System.Speech,System.Windows.Forms,System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Windows.Forms;

public static class HalodiveVoiceSandbox
{
    static readonly string[] Phrases =
        { "scroll down", "scroll up", "go to start", "mark this page", "stop listening" };
    const double MinConfidence = 0.60;

    sealed class Lab
    {
        internal int Page, Marks;
        internal bool Stopped;

        internal bool Apply(string words)
        {
            if (Stopped) return false;
            switch (words)
            {
                case "scroll down": Page = Math.Min(Page + 1, 9); break;
                case "scroll up": Page = Math.Max(Page - 1, 0); break;
                case "go to start": Page = 0; break;
                case "mark this page": Marks++; break;
                case "stop listening": Stopped = true; break;
                default: return false;
            }
            return true;
        }
    }

    static SpeechRecognitionEngine NewRecognizer()
    {
        var english = SpeechRecognitionEngine.InstalledRecognizers()
            .FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en");
        if (english == null) throw new InvalidOperationException("Install a local Windows English speech recognizer.");
        var engine = new SpeechRecognitionEngine(english);
        try
        {
            var grammar = new GrammarBuilder { Culture = english.Culture };
            grammar.Append(new Choices(Phrases));
            engine.LoadGrammar(new Grammar(grammar));
            return engine;
        }
        catch { engine.Dispose(); throw; }
    }

    public static void Check()
    {
        var lab = new Lab();
        if (lab.Apply("open browser") || !lab.Apply("scroll down") || lab.Page != 1 ||
            !lab.Apply("mark this page") || lab.Marks != 1 ||
            !lab.Apply("go to start") || !lab.Apply("scroll up") || lab.Page != 0 ||
            !lab.Apply("stop listening") || lab.Apply("scroll down"))
            throw new InvalidOperationException("Lab command boundary check failed.");
        using (var audio = new MemoryStream())
        using (var speaker = new SpeechSynthesizer())
        using (var engine = NewRecognizer())
        {
            speaker.SetOutputToWaveStream(audio);
            speaker.Speak("scroll down");
            audio.Position = 0;
            engine.SetInputToWaveStream(audio);
            var result = engine.Recognize(TimeSpan.FromSeconds(6));
            var replay = new Lab();
            if (result == null || result.Confidence < MinConfidence ||
                !replay.Apply(result.Text) || replay.Page != 1)
                throw new InvalidOperationException("Local synthetic speech did not move the fixture to page 2.");
            engine.SetInputToNull();
        }
    }

    public static void Run()
    {
        Application.EnableVisualStyles();
        var lab = new Lab();
        using (var engine = NewRecognizer())
        using (var form = new Form())
        using (var timeout = new Timer { Interval = 120000 })
        {
            form.Text = "Halodive Voice Lab (this window only)";
            form.ClientSize = new Size(520, 235);
            form.StartPosition = FormStartPosition.CenterScreen;
            form.KeyPreview = true;
            var state = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 19) };
            var help = new Label { Dock = DockStyle.Bottom, Height = 65, TextAlign = ContentAlignment.MiddleCenter,
                Text = "Say: scroll down, scroll up, go to start, mark this page, or stop listening.\r\n"
                     + "Local microphone only. Esc closes. The session ends after two minutes." };
            form.Controls.Add(state);
            form.Controls.Add(help);
            Action draw = () => state.Text = "Listening\r\nPage " + (lab.Page + 1) + " / 10   |   Marks: " + lab.Marks;
            draw();
            form.Shown += (s, e) =>
            {
                try
                {
                    engine.SetInputToDefaultAudioDevice();
                    engine.RecognizeAsync(RecognizeMode.Multiple);
                    timeout.Start();
                }
                catch (Exception problem)
                {
                    lab.Stopped = true;
                    state.Text = "Not listening: " + problem.Message;
                }
            };
            engine.SpeechRecognized += (s, e) =>
            {
                if (e.Result.Confidence < MinConfidence || form.IsDisposed) return;
                string words = e.Result.Text;
                try
                {
                    form.BeginInvoke((Action)(() =>
                    {
                        if (!lab.Apply(words)) return;
                        if (lab.Stopped) form.Close(); else draw();
                    }));
                }
                catch (InvalidOperationException) { }
            };
            form.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) form.Close(); };
            timeout.Tick += (s, e) => form.Close();
            form.FormClosing += (s, e) =>
            {
                lab.Stopped = true;
                timeout.Stop();
                try { engine.RecognizeAsyncCancel(); } catch (InvalidOperationException) { }
            };
            Application.Run(form);
        }
    }
}
'@
if ($Check) {
    [HalodiveVoiceSandbox]::Check()
    'PASS: local synthetic speech, bounded actions, unsupported command rejection, and stop.'
} else {
    [HalodiveVoiceSandbox]::Run()
}
