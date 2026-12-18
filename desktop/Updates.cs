using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

namespace Halodive
{
sealed partial class Desktop
{
    const string Repository = "Adhyan-25/halodive";
    static readonly string GitHub = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI", "gh.exe");
    static readonly Version BuildNumber = new Version(Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
    sealed class Asset { public string name { get; set; } public string digest { get; set; } }
    sealed class Release
    {
        public string tag_name { get; set; }
        public bool prerelease { get; set; }
        public bool draft { get; set; }
        public Asset[] assets { get; set; }
        public Version Number;
        public string Hash;
    }

    static string RunGitHub(string arguments)
    {
        var start = new ProcessStartInfo(GitHub, arguments) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, WorkingDirectory = Native.Data
        };
        start.EnvironmentVariables["GH_PROMPT_DISABLED"] = "1";
        start.EnvironmentVariables["GH_HOST"] = "github.com";
        using (var child = Process.Start(start))
        {
            var output = child.StandardOutput.ReadToEndAsync();
            child.BeginErrorReadLine();
            if (!child.WaitForExit(90000))
            {
                child.Kill();
                throw new TimeoutException();
            }
            if (child.ExitCode != 0) throw new WebException();
            return output.Result;
        }
    }

    static WebClient ReleaseClient()
    {
        var client = new WebClient();
        client.Headers[HttpRequestHeader.UserAgent] = "Halodive/" + BuildNumber;
        client.Headers[HttpRequestHeader.CacheControl] = "no-cache";
        return client;
    }

    static Release FindUpdate()
    {
        string path = "repos/" + Repository + "/releases?per_page=100";
        string data;
        using (var client = ReleaseClient())
            data = File.Exists(GitHub) ? RunGitHub("api " + path) : client.DownloadString("https://api.github.com/" + path);
        var releases = new JavaScriptSerializer { MaxJsonLength = 8388608 }.Deserialize<Release[]>(data);
        Release best = null;
        foreach (var release in releases)
        {
            if (release.draft || release.prerelease) continue;
            var match = Regex.Match(release.tag_name ?? "", @"\Adesktop-v([0-9]+\.[0-9]+\.[0-9]+)\z");
            Version number;
            if (!match.Success || !Version.TryParse(match.Groups[1].Value, out number) ||
                number <= BuildNumber || (best != null && number <= best.Number)) continue;
            var asset = (release.assets ?? new Asset[0]).FirstOrDefault(a => a.name == "Halodive.exe");
            if (asset == null || !Regex.IsMatch(asset.digest ?? "", @"\Asha256:[a-fA-F0-9]{64}\z")) continue;
            release.Number = number;
            release.Hash = asset.digest.Substring(7);
            best = release;
        }
        return best;
    }

    static string PrepareUpdate(Release release)
    {
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "Halodive.exe");
        if (File.Exists(GitHub))
            RunGitHub("release download " + release.tag_name + " -R " + Repository + " -p Halodive.exe -O \"" + file + "\"");
        else using (var client = ReleaseClient())
            client.DownloadFile("https://github.com/" + Repository + "/releases/download/" + release.tag_name + "/Halodive.exe", file);
        using (var hash = SHA256.Create())
        using (var source = File.OpenRead(file))
        {
            string found = BitConverter.ToString(hash.ComputeHash(source)).Replace("-", "");
            if (!String.Equals(found, release.Hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        }
        var assembly = AssemblyName.GetAssemblyName(file);
        if (assembly.Name != "Halodive" || assembly.Version.ToString(3) != release.Number.ToString()) throw new InvalidDataException();
        using (var check = Process.Start(new ProcessStartInfo(file, "--verify-package") { UseShellExecute = false, CreateNoWindow = true }))
            if (!check.WaitForExit(30000) || check.ExitCode != 0) throw new InvalidDataException();
        return file;
    }

    void InitUpdates()
    {
        var status = Get<TextBlock>("UpdateStatus");
        Get<TextBlock>("BuildVersion").Text = "Halodive " + BuildNumber;
        var button = Btn("CheckUpdates");
        StylePrimary(button);
        Release offer = null;
        button.Click += async delegate
        {
            button.IsEnabled = false;
            try
            {
                if (offer == null)
                {
                    status.Text = "Checking GitHub…";
                    offer = await Task.Run(() => FindUpdate());
                    status.Text = offer == null ? "No newer Windows release is available." :
                        "Version " + offer.Number + " is available. Save any changes before restarting.";
                    if (offer != null) button.Content = "Install and restart";
                    return;
                }
                status.Text = "Downloading and verifying Halodive " + offer.Number + "…";
                string file = await Task.Run(() => PrepareUpdate(offer));
                if (closing || handsFree || talking || finishingVoice || process != null || !button.IsVisible)
                {
                    status.Text = "Restart paused. Return here when Halodive is idle.";
                    return;
                }
                Process.Start(new ProcessStartInfo(file, "--finish-update " + Process.GetCurrentProcess().Id) { UseShellExecute = false });
                Quit();
            }
            catch (Exception ex)
            {
                status.Text = ex is InvalidDataException ? "Verification failed. The current version is unchanged." :
                    ex is WebException || ex is TimeoutException ? "Can't reach the release feed. Check your connection and GitHub CLI sign-in for this private repository." :
                    "Update failed. Check that the app folder is writable and try again.";
                offer = null;
                button.Content = "Check for updates";
            }
            finally { button.IsEnabled = true; }
        };
    }

    internal static void FinishUpdate(string id)
    {
        // Run from the verified staging directory so Windows can release the installed executable.
        var stage = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        int pid;
        if (!Regex.IsMatch(stage.Name, @"\Aupdate-[a-f0-9]{32}\z") || !Int32.TryParse(id, out pid)) return;
        string target = Path.Combine(stage.Parent.FullName, "Halodive.exe");
        string backup = target + ".previous";
        string next = Path.Combine(stage.FullName, "next.exe");
        try
        {
            try
            {
                using (var parent = Process.GetProcessById(pid))
                {
                    if (!String.Equals(parent.MainModule.FileName, target, StringComparison.OrdinalIgnoreCase) ||
                        !parent.WaitForExit(15000)) throw new IOException();
                }
            }
            catch (ArgumentException) { } // The previous process already exited.
            File.Copy(Assembly.GetExecutingAssembly().Location, next);
            File.Replace(next, target, backup);
            try { Process.Start(target); }
            catch { File.Replace(backup, target, null); Process.Start(target); }
        }
        catch (Exception)
        {
            MessageBox.Show("Could not finish the update. Reopen Halodive from your desktop.", "Halodive");
        }
    }
}
}
