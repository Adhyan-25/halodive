using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Halodive
{
sealed partial class Desktop
{
    LocalDecoder decoder;

    // One private, loaded Whisper context per local hands-free session. Only
    // background recognition tasks wait on the pipe. Shortcuts stay independent.
    sealed class LocalDecoder : IDisposable
    {
        readonly Process child;
        readonly StreamWriter input;
        readonly object gate = new object();
        readonly JavaScriptSerializer codec = new JavaScriptSerializer { MaxJsonLength = 4000000 };
        readonly Task<string> ready;
        volatile bool closed;

        internal LocalDecoder(string root, string language)
        {
            child = Process.Start(new ProcessStartInfo(Path.Combine(root, "python.exe"), "-IBu -X utf8 warm_voice.py") {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
            });
            try
            {
                child.BeginErrorReadLine();
                input = new StreamWriter(child.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
                input.WriteLine(codec.Serialize(new {language}));
                ready = child.StandardOutput.ReadLineAsync();
            }
            catch { Dispose(); throw; }
        }

        internal string TryDecode(Stream clip, bool preview)
        {
            if (closed || !Monitor.TryEnter(gate, preview ? 0 : 250)) return null;
            try
            {
                if (closed || (preview && !ready.IsCompleted) || !ready.Wait(1200) ||
                    ready.Result == null || !ready.Result.Contains("\"ready\":true")) return null;
                var wave = clip as MemoryStream;
                if (wave == null || wave.Length > 1400000) return null;
                input.WriteLine(codec.Serialize(new {wave = Convert.ToBase64String(wave.ToArray()), preview}));
                var reply = child.StandardOutput.ReadLineAsync();
                if (!reply.Wait(30000) || reply.Result == null) { Dispose(); return null; }
                var data = codec.Deserialize<Dictionary<string,object>>(reply.Result);
                if (!data.ContainsKey("text")) return null;
                var text = ((string)data["text"]).Trim();
                return text.StartsWith("[") || text.StartsWith("(") ? "" : text;
            }
            catch (Exception) { Dispose(); return null; }
            finally { Monitor.Exit(gate); }
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            try { if (!child.HasExited) child.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            child.Dispose();
        }
    }

    void WarmSpeech()
    {
        if (!Microphone.Installed || decoder != null) return;
        try { decoder = new LocalDecoder(root,Microphone.Language); }
        catch (Exception) { decoder = null; }
    }

    string DecodeSpeech(Stream clip, bool preview = false)
    {
        var engine = decoder;
        if (engine != null)
        {
            var words = engine.TryDecode(clip, preview);
            if (preview) return words ?? "";
            if (!String.IsNullOrWhiteSpace(words) && !System.Text.RegularExpressions.Regex.IsMatch(
                words,@"(.{10,})\s*\1",System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return words;
            if (decoder != engine) return "";
        }
        clip.Position = 0;
        return preview ? Microphone.DecodePreview(clip) : Microphone.Decode(clip);
    }
}
}
