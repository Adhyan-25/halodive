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
    Process process;
    double[] scroll;
    long scrollWindow;
    string scrollMode;
    bool stopped;

    void Log(string label, string text)
    {
        Get<StackPanel>("Examples").Visibility = Visibility.Collapsed;
        var panel = Get<StackPanel>("Log");
        var box = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 6, 9) };
        box.Inlines.Add(new System.Windows.Documents.Run(label + "   ") {
            FontWeight = FontWeights.SemiBold, Foreground = label == "Error" ? Brushes.Firebrick : Brushes.SlateBlue
        });
        box.Inlines.Add(new System.Windows.Documents.Run(text));
        panel.Children.Add(box);
        if (panel.Children.Count > 80)
            panel.Children.RemoveAt(1);
        Get<ScrollViewer>("Feed").ScrollToEnd();
    }
    void Stop()
    {
        if (speaker != null)
            speaker.SpeakAsyncCancelAll();
        if (talking || finishingVoice)
        {
            cancelSpeech=true;
            if(mic!=null){mic.Dispose();mic=null;}
            talking=false;
            run.IsEnabled=!finishingVoice;
            Get<ProgressBar>("Level").Visibility=Visibility.Collapsed;
            Status("Cancelled");
        }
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
        run.Content = busy ? "Stop" : null;
        run.Background = (Brush) new BrushConverter().ConvertFromString(busy ? "#B13250" : "#6046D8");
        foreach (string name in new[] { "Settings", "Refresh", "Talk", "Target", "Prompt" }.Concat(modes))
            Get<Control>(name).IsEnabled = !busy;
        Get<System.Windows.Shapes.Ellipse>("Dot").Fill = busy ? Brushes.DarkOrange : Brushes.SeaGreen;
        if (!busy)
            UpdateMode();
    }
    void Begin()
    {
        var target=targets.SelectedItem as Target;
        if(mode!="Preview" && target!=null && target.Handle==0 && recentWindow!=null)
            target=recentWindow;
        StartTask(target,false);
    }
    async void StartTask(Target target,bool spoken)
    {
        if (process != null || talking || finishingVoice)
            return;
        if (String.IsNullOrWhiteSpace(prompt.Text))
        {
            Status("Type or hold to talk first.");
            prompt.Focus();
            return;
        }
        if (target == null)
            return;
        var p = new Process();
        stopped = false;
        bool complete = false;
        try
        {
            if (target.Handle != 0)
                target.Validate();
            var req = new { text = prompt.Text,
                            spoken = spoken,
                            provider = prefs.Vendor,
                            model = prefs.Model,
                            key = apiKey,
                            mode = mode,
                            hwnd = target.Handle,
                            pid = target.Pid,
                            app = target.App,
                            pointer = voicePoint ?? Native.Cursor(),
                            scroll = scrollWindow == target.Handle && scrollMode == mode ? scroll : null,
                            now = clock.Elapsed.TotalSeconds };
            p.StartInfo = new ProcessStartInfo(Path.Combine(root, "python.exe"),
                                               "-IBu dive.py") { UseShellExecute = false,
                                                                 CreateNoWindow = true,
                                                                 WorkingDirectory = root,
                                                                 RedirectStandardInput = true,
                                                                 RedirectStandardOutput = true,
                                                                 RedirectStandardError = true,
                                                                 StandardOutputEncoding = Encoding.UTF8 };
            process = p;
            Busy(true);
            Status("Planning…");
            Log("You", prompt.Text);
            p.Start();
            p.BeginErrorReadLine();
            var input = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
            await input.WriteLineAsync(json.Serialize(req));
            bool shared = false;
            while (!stopped)
            {
                var line = await p.StandardOutput.ReadLineAsync();
                if (line == null || stopped)
                    break;
                var evt = json.Deserialize<Dictionary<string, object>>(line);
                string kind = (string)evt["kind"], text = (string)evt["text"];
                switch (kind)
                {
                case "frame":
                    if (!shared)
                    {
                        Show();
                        string q = "Send screenshots of " + target.Title + " and your request to " + prefs.Vendor +
                                   " for this task? Visible information may include sensitive data.";
                        if (MessageBox.Show(w, q, "Share this window?", MessageBoxButton.YesNo,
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
                    int width = (int)evt["width"], height = (int)evt["height"];
                    Task<string> shot = Task.Run(() => Native.Capture(target, width, height));
                    if (await Task.WhenAny(shot, Task.Delay(5000)) != shot)
                        throw new Exception("The window did not respond.");
                    if (!stopped)
                        await input.WriteLineAsync(json.Serialize(new { ok = true, image = await shot }));
                    break;
                case "confirm":
                    Show();
                    Status("Waiting for approval");
                    string title = target.Handle == 0 ? "Windows" : target.Title;
                    if (target.Handle != 0)
                        target.Validate();
                    if (MessageBox.Show(w, mode + "  ·  " + title + "\n\n" + text + "\n\nAllow this step?", "Halodive",
                                        MessageBoxButton.YesNo, MessageBoxImage.Question,
                                        MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        Stop();
                        break;
                    }
                    if (stopped)
                        break;
                    if (target.Handle != 0)
                        target.Validate();
                    if ((bool)evt["focus"])
                    {
                        if (!Native.SetForegroundWindow(new IntPtr(target.Handle)))
                            throw new Exception("Windows did not grant focus. No input sent.");
                        await Task.Delay(250);
                    }
                    if (!stopped)
                        await input.WriteLineAsync("{\"ok\":true}");
                    break;
                case "scroll":
                    scrollWindow = target.Handle;
                    scrollMode = mode;
                    scroll = new[] { clock.Elapsed.TotalSeconds, 0.0, Convert.ToDouble(evt["dy"]) };
                    break;
                case "status":
                    Status(text);
                    break;
                case "done":
                    complete = true;
                    Status(mode == "Preview" ? "Preview complete" : "Finished");
                    break;
                case "error":
                    if(spoken)Show();
                    complete = true;
                    Status("Action unavailable");
                    Log("Error", text);
                    break;
                default:
                    if (kind == "point")
                        Native.Mark((int)evt["x"], (int)evt["y"]);
                    if(spoken && kind!="step" && kind!="point")Show();
                    Log(kind == "step" ? "Sent" : kind == "reply" ? "Halodive" : mode, text+(kind=="step" && target.Handle!=0?"  ·  "+target.App:""));
                    if (prefs.Speech && kind != "step")
                    {
                        try
                        {
                            if (speaker == null)
                                speaker = new SpeechSynthesizer();
                            speaker.SpeakAsync(text);
                        }
                        catch
                        {
                            Status("Voice output unavailable");
                        }
                    }
                    break;
                }
            }
            if (!complete && !stopped)
                throw new Exception("The local engine exited unexpectedly.");
        }
        catch (Exception ex)
        {
            if (!closing && !stopped)
            {
                if(spoken)Show();
                Log("Error", ex.Message);
                Status("Could not finish");
            }
        }
        finally
        {
            try
            {
                if (!p.HasExited)
                    p.Kill();
            }
            catch (InvalidOperationException)
            {
            }
            p.Dispose();
            process = null;
            if (!closing)
            {
                Busy(false);
                if (stopped)
                {
                    Status("Stopped");
                    Log("Stopped", "No further actions.");
                }
            }
        }
    }
}
}
