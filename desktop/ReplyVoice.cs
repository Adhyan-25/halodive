using System;
using System.IO;
using System.Media;
using System.Net;
using System.Speech.Synthesis;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace Halodive
{
sealed partial class Desktop
{
    static readonly string[] LanguageCodes = { "en", "auto", "hi", "es", "fr", "de", "pt", "ar", "zh", "ja", "ko", "ru", "it", "bn", "ta", "te", "ur", "nl" };
    static readonly string[] LanguageNames = { "English", "Detect automatically", "Hindi", "Spanish", "French", "German", "Portuguese", "Arabic", "Chinese", "Japanese", "Korean", "Russian", "Italian", "Bengali", "Tamil", "Telugu", "Urdu", "Dutch" };
    readonly ComboBox languagePicker = new ComboBox(), voiceOutput = new ComboBox();
    HttpWebRequest voiceRequest;
    SoundPlayer player;
    bool VoicePlaying
    {
        get { return voiceRequest != null || (speaker != null && speaker.State == SynthesizerState.Speaking); }
    }
    void Silence()
    {
        if (speaker != null) speaker.SpeakAsyncCancelAll();
        if (voiceRequest != null) voiceRequest.Abort();
        voiceRequest = null;
        if (player != null) player.Stop();
        player = null;
    }

    void SpeakWindows(string text)
    {
        try
        {
            if (speaker == null) speaker = new SpeechSynthesizer();
            speaker.SpeakAsync(text);
        }
        catch (Exception) { Status("Windows speech unavailable"); }
    }

    async void SpeakReply(string text)
    {
        if (!prefs.CloudSpeech || prefs.LocalOnly || prefs.Vendor != "OpenAI" ||
            String.IsNullOrWhiteSpace(apiKey) || text.Length > 4096)
        {
            SpeakWindows(text);
            return;
        }
        Silence();
        var request = (HttpWebRequest)WebRequest.Create("https://api.openai.com/v1/audio/speech");
        request.Proxy = null;
        request.AllowAutoRedirect = false;
        request.Method = "POST";
        request.ContentType = "application/json";
        request.Timeout = request.ReadWriteTimeout = 15000;
        request.Headers["Authorization"] = "Bearer " + apiKey;
        var data = Encoding.UTF8.GetBytes(json.Serialize(new {
            model = "gpt-4o-mini-tts", voice = "coral", input = text, response_format = "wav"
        }));
        request.ContentLength = data.Length;
        voiceRequest = request;
        try
        {
            using (var audio = new MemoryStream())
            {
                await Task.Run(() =>
                {
                    using (var input = request.GetRequestStream()) input.Write(data, 0, data.Length);
                    using (var response = request.GetResponse())
                    using (var source = response.GetResponseStream())
                    {
                        byte[] block = new byte[32768];
                        int n;
                        while ((n = source.Read(block, 0, block.Length)) > 0)
                        {
                            if (audio.Length + n > 24000000) throw new InvalidDataException();
                            audio.Write(block, 0, n);
                        }
                    }
                });
                if (voiceRequest != request) return;
                audio.Position = 0;
                using (var sound = new SoundPlayer(audio))
                {
                    player = sound;
                    await Task.Run(() => { if (voiceRequest == request) sound.PlaySync(); });
                }
            }
        }
        catch (Exception)
        {
            if (voiceRequest == request)
            {
                Status("Using Windows speech");
                SpeakWindows(text);
            }
        }
        finally { if (voiceRequest == request) { voiceRequest = null; player = null; } }
    }
}
}
