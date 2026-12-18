using System;
using System.IO;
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
    readonly CheckBox quickQuestions = new CheckBox {
        Content = "Quick answers with Qwen3 0.6B", MinHeight = 32,
        VerticalContentAlignment = VerticalAlignment.Center
    };
    CancellationTokenSource quickSetup;
    CancellationTokenSource quickWarm;
    long nextQuickWarm, answerTurn;
    bool answerPrepared;
    const string QuickModel = "qwen3:0.6b";

    // Leave the graphics memory to the larger vision model first. Starting
    // the two loads together can make Ollama evict the smaller model.
    bool QuickReady { get { return prefs.QuickQuestions && localWarm == null && quickWarm == null; } }

    async void WarmQuickModel(bool refresh = false)
    {
        if (!QuickReady || closing || (liveTarget != null && RealtimeEnabled) ||
            (!refresh && clock.ElapsedMilliseconds < nextQuickWarm)) return;
        // Loading GPU kernels for the first time may take tens of seconds.
        // This timeout only applies to background loading, never a voice turn.
        var warm = quickWarm = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var model = new LocalVisionCatalog { Id = QuickModel };
        try
        {
            await Task.Run(() => model.Preload(warm.Token, 1024));
            if (quickWarm == warm) nextQuickWarm = clock.ElapsedMilliseconds + 240000;
        }
        catch (Exception)
        {
            if (quickWarm == warm) nextQuickWarm = clock.ElapsedMilliseconds + 30000;
        }
        finally
        {
            if (quickWarm == warm) quickWarm = null;
            warm.Dispose();
        }
    }

    void ResetAnswerTurn()
    {
        answerTurn++;
        answerPrepared = false;
    }

    // Give the idle worker only the current question. Its Python classifier
    // checks for context, commands and incomplete phrases before using Ollama.
    // The worker never writes a response until the matching task is dispatched.
    static readonly Regex QuestionStart = new Regex(
        @"^(?:what (?:is|are)|what's|who (?:is|was)|define) [\w '-]{2,78}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex UnfinishedQuestion = new Regex(
        @"\b(?:a|an|the|for|from|to|of|on|in|with|by|about|at|is|are|was|called|named)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    void PrepareAnswer(string words)
    {
        if (!QuickReady || answerPrepared || !LiveFor(spokenTarget) || RealtimeEnabled ||
            !heardReliably || !talking || cancelSpeech || closing || process != null ||
            standby == null || words.Length > 120 || !QuestionStart.IsMatch(words) ||
            UnfinishedQuestion.IsMatch(words)) return;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(json.Serialize(new { prepareAnswer = words, answerTurn }) + "\n");
            // This single, short record precedes the final line on the same
            // pipe. No simultaneous writers and no extra response to drain.
            standby.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
            standby.StandardInput.BaseStream.Flush();
            answerPrepared = true;
        }
        catch (IOException) { DropWorker(); }
        catch (InvalidOperationException) { DropWorker(); }
    }

    void AddDeciderSettings(Panel panel)
    {
        var box = new StackPanel();
        box.Children.Add(quickQuestions);
        var help = new TextBlock {
            Text = "Optional · 523 MB in Ollama. Live view can prepare a short answer while you speak. Only the question goes to this model. Screen tasks go straight to your planner.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 9)
        };
        help.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        box.Children.Add(help);
        const string title = "Download or test quick answers";
        var install = new Button { Content = title, MinHeight = 38 };
        install.Click += async delegate {
            if (quickSetup != null) { quickSetup.Cancel(); return; }
            var setup = quickSetup = new CancellationTokenSource();
            var model = new LocalVisionCatalog { Id = QuickModel };
            install.Content = "Cancel";
            quickQuestions.IsEnabled = false;
            var progress = new Progress<string>(line => { if (quickSetup == setup) help.Text = line; });
            try
            {
                help.Text = "Checking Ollama on this PC…";
                var tags = await Task.Run(() => LocalVisionCatalog.Installed(setup.Token));
                if (!tags.Contains(model.Id))
                {
                    await Task.Run(() => model.Pull(setup.Token, (line, fraction) =>
                        ((IProgress<string>)progress).Report(line)));
                }
                help.Text = "Testing a sample question…";
                await Task.Run(() => model.TestDecider(setup.Token));
                setup.Token.ThrowIfCancellationRequested();
                quickQuestions.IsChecked = true;
                help.Text = "Quick answers are ready. Save to apply.";
            }
            catch (Exception)
            {
                help.Text = setup.IsCancellationRequested ? "Setup cancelled." :
                    "Could not test Qwen3. Open Ollama, check free disk space and try again.";
            }
            finally
            {
                quickSetup = null;
                setup.Dispose();
                install.Content = title;
                quickQuestions.IsEnabled = true;
            }
        };
        box.Children.Add(install);
        panel.Children.Add(box);
    }
}
}
