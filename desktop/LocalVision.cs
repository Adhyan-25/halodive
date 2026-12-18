using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Halodive
{
sealed class LocalVisionCatalog
{
    public string Id;
    public double Download, Ram, Vram;
    public static readonly LocalVisionCatalog[] All = {
        new LocalVisionCatalog { Id = "qwen3-vl:2b", Download = 1.9, Ram = 8, Vram = 0 },
        new LocalVisionCatalog { Id = "qwen3-vl:4b", Download = 3.3, Ram = 16, Vram = 6 },
        new LocalVisionCatalog { Id = "qwen3-vl:8b", Download = 6.2, Ram = 24, Vram = 10 }
    };

    public bool Fits(Hardware h)
    {
        return h.RamGB >= Ram * 0.94 && h.VramGB >= Vram * 0.95;
    }

    public static LocalVisionCatalog Recommend(Hardware h, HashSet<string> installed)
    {
        return All.LastOrDefault(model => model.Fits(h) &&
            (installed.Contains(model.Id) || h.FreeGB >= model.Download + 2));
    }

    public override string ToString()
    {
        return "Qwen3 VL  " + Id.Split(':')[1].ToUpperInvariant() + "    ·    " + Download.ToString("0.0") + " GB";
    }

    // Use only Ollama on this PC. Never send desktop preferences, private
    // images or API keys as part of a scan, installation or benchmark.
    static void Request(string route, object body, CancellationToken cancel,
                        Func<Dictionary<string,object>,bool> consume)
    {
        var codec = new JavaScriptSerializer();
        var http = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:11434/api/" + route);
        http.Proxy = null;
        http.AllowAutoRedirect = false;
        http.KeepAlive = false;
        http.Timeout = http.ReadWriteTimeout = route == "tags" ? 3500 : 120000;
        using (cancel.Register(http.Abort))
        {
            cancel.ThrowIfCancellationRequested();
            if (body != null)
            {
                var data = Encoding.UTF8.GetBytes(codec.Serialize(body));
                http.Method = "POST";
                http.ContentType = "application/json";
                http.ContentLength = data.Length;
                using (var writer = http.GetRequestStream()) writer.Write(data,0,data.Length);
            }
            using (var response = (HttpWebResponse)http.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream()))
            {
                if (response.StatusCode != HttpStatusCode.OK) throw new IOException("Unexpected Ollama response.");
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    cancel.ThrowIfCancellationRequested();
                    var record = codec.Deserialize<Dictionary<string,object>>(line);
                    if (record.ContainsKey("error")) throw new IOException("Ollama could not complete the request.");
                    if (consume(record)) return;
                }
                throw new IOException("Ollama disconnected before completion.");
            }
        }
    }

    public static HashSet<string> Installed(CancellationToken cancel)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Request("tags", null, cancel, row => {
            foreach (Dictionary<string,object> model in (System.Collections.IEnumerable)row["models"])
                found.Add((string)model["name"]);
            return true;
        });
        return found;
    }

    public void Preload(CancellationToken cancel, int context = 0)
    {
        // An empty generate loads the weights without a prompt, image or history.
        var load = context > 0
            ? (object)new { model = Id, stream = false, keep_alive = "5m", options = new { num_ctx = context } }
            : new { model = Id, stream = false, keep_alive = "5m" };
        Request("generate", load,
            cancel, row => row.ContainsKey("done") && Equals(row["done"], true));
    }

    public void Pull(CancellationToken cancel, Action<string,double> update)
    {
        var watch = Stopwatch.StartNew();
        Request("pull", new { model = Id, stream = true }, cancel, row => {
            string status = (string)row["status"];
            if (status == "success") return true;
            if (watch.ElapsedMilliseconds < 100) return false;
            watch.Restart();
            double total = row.ContainsKey("total") ? Convert.ToDouble(row["total"]) : 0;
            double done = row.ContainsKey("completed") ? Convert.ToDouble(row["completed"]) : 0;
            update(total > 0 ? "Downloading model layer · " + (done / 1000000).ToString("0.#") +
                " of " + (total / 1000000).ToString("0.#") + " MB" : status, total > 0 ? done / total : -1);
            return false;
        });
        if (!Installed(cancel).Contains(Id)) throw new IOException("Ollama did not list the downloaded model.");
    }

    public void TestDecider(CancellationToken cancel)
    {
        Request("generate", new { model = Id, stream = false, think = false, keep_alive = "5m",
            prompt = "Reply with just the number 42.", options = new { temperature = 0, num_predict = 12, num_ctx = 1024 } },
            cancel, row => {
                if (!System.Text.RegularExpressions.Regex.IsMatch((string)row["response"], @"\b42\b"))
                    throw new IOException("Quick answer test failed.");
                return true;
            });
    }

    public double Test(CancellationToken cancel)
    {
        string card;
        using (var image = new System.Drawing.Bitmap(360,150))
        using (var g = System.Drawing.Graphics.FromImage(image))
        using (var font = new System.Drawing.Font("Arial",64,System.Drawing.FontStyle.Bold))
        using (var buffer = new MemoryStream())
        {
            g.Clear(System.Drawing.Color.Navy);
            g.DrawString("7284",font,System.Drawing.Brushes.White,46,21);
            image.Save(buffer,System.Drawing.Imaging.ImageFormat.Png);
            card = Convert.ToBase64String(buffer.ToArray());
        }
        var watch = Stopwatch.StartNew();
        Request("generate", new { model = Id, images = new[] { card }, stream = false, think = false,
            prompt = "Read the four digits. Respond with the number only.", options = new { temperature = 0, num_predict = 100 } },
            cancel, row => {
                if (!System.Text.RegularExpressions.Regex.IsMatch((string)row["response"], @"\b7284\b"))
                    throw new IOException("The model did not read the test card correctly. Try a different size.");
                return true;
            });
        return watch.Elapsed.TotalSeconds;
    }
}

sealed partial class Desktop
{
    string pendingLocalVision;
    void OpenModelManager()
    {
        var dialog = new Window { Owner = w, Title = "Local vision", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 458, SizeToContent = SizeToContent.Height, MaxHeight = SystemParameters.WorkArea.Height - 28,
            ResizeMode = ResizeMode.NoResize, FontFamily = w.FontFamily,
            FontSize = 13, Resources = w.Resources };
        dialog.SetResourceReference(Control.BackgroundProperty, "Page");
        dialog.SetResourceReference(Control.ForegroundProperty, "Ink");
        var panel = new StackPanel { Margin = new Thickness(20) };
        dialog.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var specs = new TextBlock { Text = "Checking your PC…", TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
        var choice = new ComboBox { MinHeight = 40, Margin = new Thickness(0,10,0,6), ItemsSource = LocalVisionCatalog.All };
        System.Windows.Automation.AutomationProperties.SetName(choice,"Vision model size");
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0,6,0,8) };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var meter = new ProgressBar { Height = 5, Maximum = 1, IsIndeterminate = true, Margin = new Thickness(0,7,0,10) };
        var buttons = new WrapPanel();
        var action = new Button { Content = "Download", IsEnabled = false, MinHeight = 38, Padding = new Thickness(12,6,12,6) };
        StylePrimary(action);
        var use = new Button { Content = "Use locally", IsEnabled = false, MinHeight = 38, Padding = new Thickness(12,6,12,6) };
        var hybrid = new Button { Content = "OpenRouter fallback", IsEnabled = false, MinHeight = 38, Padding = new Thickness(12,6,12,6) };
        var again = new Button { Content = "Scan again", MinHeight = 38, Padding = new Thickness(12,6,12,6) };
        var close = new Button { Content = "Close", MinHeight = 38, Padding = new Thickness(12,6,12,6) };
        foreach (var button in new[] { action,use,hybrid,again,close })
        {
            button.Margin = new Thickness(0,0,6,6);
            buttons.Children.Add(button);
        }
        panel.Children.Add(new TextBlock { Text = "Local vision", FontWeight = FontWeights.SemiBold, FontSize = 21,
            Margin = new Thickness(0,0,0,12) });
        panel.Children.Add(new TextBlock { Text = "Local vision can be slower. Your PC processes every image. A smaller model can respond faster when graphics memory is limited.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12) });
        bool openApi = false;
        var api = new Button { Content = "Use an API key instead", MinHeight = 38, Margin = new Thickness(0,0,0,12) };
        api.Click += delegate { openApi = true; dialog.Close(); };
        panel.Children.Add(api);
        var hardwareCard = new Border { Child = specs, CornerRadius = new CornerRadius(10), Padding = new Thickness(12) };
        hardwareCard.SetResourceReference(Border.BackgroundProperty, "Stripe");
        panel.Children.Add(hardwareCard);
        foreach (var item in new UIElement[] { choice,detail,message,meter,buttons }) panel.Children.Add(item);
        AddNote(panel, "The scan stays on your PC. Downloads use Ollama. The speed test reads a generated card, never your screen. Use locally saves your selection immediately.", "Local model setup and privacy");
        Hardware pc = null;
        var installed = new HashSet<string>();
        bool online = false, busy = false;
        var cancel = new CancellationTokenSource();
        Action showChoice = delegate {
            var model = choice.SelectedItem as LocalVisionCatalog;
            if (pc == null || model == null) return;
            bool exists = installed.Contains(model.Id);
            var best = LocalVisionCatalog.Recommend(pc,installed);
            detail.Text = (model == best ? "Recommended for this PC. " : "") + (exists ? "Already installed. " : "Download about " + model.Download.ToString("0.#") + " GB. ") +
                "Needs about " + model.Ram + " GB RAM" + (model.Vram == 0 ? ". CPU inference can be slow." : " and " + model.Vram + " GB dedicated video memory.");
            bool space = pc.FreeGB >= model.Download + 2;
            action.Content = !online ? "Install / open Ollama" : exists ? "Test vision" : "Download model";
            action.IsEnabled = !busy && (!online || exists || (model.Fits(pc) && space));
            use.IsEnabled = !busy && online && exists;
            hybrid.IsEnabled = use.IsEnabled && Get<CheckBox>("LocalOnly").IsChecked != true;
            hybrid.ToolTip = "Select OpenRouter as the planner and use this installed model when cloud vision is unavailable.";
            message.Text = !online ? "Ollama is not responding on this PC. Install Ollama for Windows and open it, then scan again. No cloud connection is used." :
                !exists && !space ? "Not enough free disk space. Allow " + model.Download.ToString("0.#") + " GB plus 2 GB working space. " + pc.FreeGB.ToString("0.#") + " GB is free." :
                !model.Fits(pc) ? "This size may exceed your PC’s capacity." :
                exists ? "Ready to test or select." : "The model will be saved in your Ollama library.";
        };
        Action<bool> setBusy = value => {
            busy = value;
            choice.IsEnabled = again.IsEnabled = !busy;
            meter.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            meter.IsIndeterminate = busy;
            close.Content = busy ? "Cancel" : "Close";
            if (busy) action.IsEnabled = use.IsEnabled = hybrid.IsEnabled = false;
            else showChoice();
        };
        Action scan = async delegate {
            setBusy(true);
            try
            {
                pc = await Task.Run(() => Hardware.Scan());
                specs.Text = pc.Cpu + "\n" + pc.Gpu + "  ·  " + pc.VramGB.ToString("0.#") + " GB dedicated\n" +
                    pc.RamGB.ToString("0.#") + " GB RAM  ·  " + pc.AvailableGB.ToString("0.#") + " GB available\n" +
                    pc.FreeGB.ToString("0.#") + " GB free on " + pc.Drive;
                online = false;
                try { installed = await Task.Run(() => LocalVisionCatalog.Installed(cancel.Token)); online = true; }
                catch (Exception) { installed.Clear(); }
                choice.SelectedItem = LocalVisionCatalog.Recommend(pc,installed) ?? LocalVisionCatalog.All[0];
                setBusy(false);
            }
            catch (Exception) { setBusy(false); message.Text = "Could not read the hardware information."; }
        };
        choice.SelectionChanged += delegate { if (!busy) showChoice(); };
        again.Click += delegate { scan(); };
        close.Click += delegate { dialog.Close(); };
        dialog.Closed += delegate { cancel.Cancel(); };
        dialog.Loaded += delegate { scan(); };
        action.Click += async delegate {
            var model = choice.SelectedItem as LocalVisionCatalog;
            if (model == null || busy) return;
            if (!online)
            {
                try { Process.Start(new ProcessStartInfo("https://ollama.com/download/windows") { UseShellExecute = true }); }
                catch (Exception) { message.Text = "Get Ollama at ollama.com/download/windows"; }
                return;
            }
            setBusy(true);
            try
            {
                if (!installed.Contains(model.Id))
                {
                    message.Text = "Connecting to the model library…";
                    await Task.Run(() => model.Pull(cancel.Token, (line, fraction) =>
                        dialog.Dispatcher.BeginInvoke(new Action(() => {
                            if (!busy || cancel.IsCancellationRequested) return;
                            message.Text = line;
                            meter.IsIndeterminate = fraction < 0;
                            if (fraction >= 0) meter.Value = Math.Min(1,fraction);
                        }))));
                    installed.Add(model.Id);
                }
                message.Text = "Testing vision locally…";
                meter.IsIndeterminate = true;
                double time = await Task.Run(() => model.Test(cancel.Token));
                setBusy(false);
                message.Text = "Test passed. The model read the card in " + time.ToString("0.00") + " seconds.";
            }
            catch (Exception ex)
            {
                setBusy(false);
                message.Text = ex is IOException ? ex.Message :
                    ex is WebException ? "Can't reach Ollama on this PC. Open Ollama, check that its local service is running, then scan again." :
                    "Ollama could not finish. Check that its local service is running and that the model drive has free space, then try again.";
            }
        };
        use.Click += delegate {
            var model = (LocalVisionCatalog)choice.SelectedItem;
            providers.SelectedItem = "Ollama";
            Get<TextBox>("Model").Text = model.Id;
            dialog.Close();
            Save();
        };
        hybrid.Click += delegate {
            pendingLocalVision = ((LocalVisionCatalog)choice.SelectedItem).Id;
            dialog.Close();
            ShowSettingsTab(0);
            providers.SelectedItem = "OpenRouter";
            Get<PasswordBox>("Secret").BringIntoView();
            Get<PasswordBox>("Secret").Focus();
            Status("Fallback selected. Check your OpenRouter key and save settings.");
        };
        dialog.ShowDialog();
        if (openApi && !closing)
        {
            ShowSettingsTab(0);
            if (!NeedsKey((string)providers.SelectedItem)) providers.SelectedItem = "OpenRouter";
            var secret = Get<PasswordBox>("Secret");
            secret.BringIntoView();
            secret.Focus();
        }
    }
}
}
