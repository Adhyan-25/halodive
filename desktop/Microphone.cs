using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Halodive
{
sealed class Microphone : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format
    {
        public short tag, channels;
        public int rate, bytes;
        public short align, bits, extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public IntPtr data;
        public int length, recorded;
        public IntPtr user;
        public int flags, loops;
        public IntPtr next, reserved;
    }
    [DllImport("winmm.dll")]
    static extern int waveInGetNumDevs();
    [DllImport("winmm.dll")]
    static extern int waveInGetDevCapsW(IntPtr id, IntPtr caps, int len);
    [DllImport("winmm.dll")]
    static extern int waveInOpen(out IntPtr h, int id, ref Format f, IntPtr cb, IntPtr instance, int flags);
    [DllImport("winmm.dll")]
    static extern int waveInPrepareHeader(IntPtr h, IntPtr b, int len);
    [DllImport("winmm.dll")]
    static extern int waveInUnprepareHeader(IntPtr h, IntPtr b, int len);
    [DllImport("winmm.dll")]
    static extern int waveInAddBuffer(IntPtr h, IntPtr b, int len);
    [DllImport("winmm.dll")]
    static extern int waveInStart(IntPtr h);
    [DllImport("winmm.dll")]
    static extern int waveInReset(IntPtr h);
    [DllImport("winmm.dll")]
    static extern int waveInClose(IntPtr h);
    // 40 ms per block at 16 kHz mono PCM. Only inspect completed headers.
    const int block = 1280, blocks = 800, capacity = blocks * block;
    readonly int length = Marshal.SizeOf(typeof(Header));
    readonly int flagsOffset = Marshal.OffsetOf(typeof(Header), "flags").ToInt32();
    IntPtr device, buffer, header;
    int prepared, consumed, active, quiet, level, first = -1;
    internal int VoiceEnd { get { return consumed - quiet; } }
    internal int LastSound { get; private set; }
    internal int QuietBlocks { get { return quiet; } }
    internal int PhraseBlocks { get { return first < 0 ? 0 : consumed - first; } }
    internal bool NeedsRotation { get { return consumed >= blocks - 4 || consumed >= 680 && active == 0; } }
    int phraseStart;
    internal void AdvancePhrase()
    {
        phraseStart = consumed;
        first = -1;
        active = quiet = level = 0;
        strongest = 0;
    }
    readonly Stream replay;
    readonly Stopwatch replayClock;
    double strongest;
    internal bool PhraseEnded
    {
        get {
            return active >= 4 && quiet >= 6;
        }
    }
    internal bool HasVoice
    {
        get {
            return active >= 4;
        }
    }
    static void Check(int code)
    {
        if (code != 0)
            throw new Exception("Cannot open microphone (" + code + "). Choose another input in Settings.");
    }
    internal static List<string> Devices()
    {
        var names = new List<string> { "Windows default" };
        var mem = Marshal.AllocHGlobal(80);
        try
        {
            for (int i = 0; i < waveInGetNumDevs(); i++)
            {
                string label =
                    waveInGetDevCapsW(new IntPtr(i), mem, 80) == 0 ? Marshal.PtrToStringUni(mem + 8) : "Input " + i;
                names.Add(label);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(mem);
        }
        return names;
    }
    // Replay 16 kHz mono PCM through the same polling and endpoint logic.
    internal Microphone(Stream pcm)
    {
        var copy = new MemoryStream();
        pcm.CopyTo(copy);
        copy.Position = 0;
        replay = copy;
        buffer = Marshal.AllocHGlobal(capacity);
        Marshal.Copy(new byte[capacity], 0, buffer, capacity);
        replayClock = Stopwatch.StartNew();
    }
    internal Microphone(string name)
    {
        var format = new Format { tag = 1, channels = 1, rate = 16000, bytes = 32000, align = 2, bits = 16 };
        int index = Devices().IndexOf(name);
        if (index < 0)
            throw new Exception("Microphone disconnected. Choose a new input in Settings.");
        try
        {
            Check(waveInOpen(out device, index - 1, ref format, IntPtr.Zero, IntPtr.Zero, 0));
            header = Marshal.AllocHGlobal(length * blocks);
            buffer = Marshal.AllocHGlobal(capacity);
            Marshal.Copy(new byte[capacity], 0, buffer, capacity);
            for (int i = 0; i < blocks; i++)
            {
                IntPtr h = header + i * length;
                Marshal.StructureToPtr(new Header { data = buffer + i * block, length = block }, h, false);
                Check(waveInPrepareHeader(device, h, length));
                prepared++;
                Check(waveInAddBuffer(device, h, length));
            }
            Check(waveInStart(device));
        }
        catch
        {
            Dispose();
            throw;
        }
    }
    void Observe(IntPtr samples)
    {
        int peak = 0;
        double energy = 0;
        for (int i = 0; i < block; i += 2)
        {
            int sample = Marshal.ReadInt16(samples, i);
            energy += sample * sample;
            peak = Math.Max(peak, Math.Abs(sample));
        }
        level = Math.Min(100, (int)Math.Sqrt(peak * 0.6));
        double rms = Math.Sqrt(energy / (block / 2));
        // A soft word below the normal voice threshold still invalidates
        // the early transcript so we capture the end of the phrase.
        if (rms > 32) LastSound = consumed + 1;
        strongest = Math.Max(strongest * 0.99, rms);
        if (rms >= Math.Max(55, strongest * 0.085))
        {
            if (active == 0) first = Math.Max(phraseStart, consumed - 4);
            active++;
            quiet = 0;
        }
        else if (++quiet >= 8 && active < 4)
            active = 0;
    }
    int sentBlocks;
    internal void StartStreaming()
    {
        // A local launch can hand an already-running microphone to Live view.
        // Never forward audio captured before the shared session began.
        sentBlocks = consumed;
    }
    internal byte[] Drain()
    {
        // The first drain can cover several seconds of connection setup.
        // Keep the backlog in the original buffer and send bounded chunks.
        int n = Math.Min(25, consumed - sentBlocks);
        if (n <= 0) return null;
        var copy = new byte[n * block];
        Marshal.Copy(buffer + sentBlocks * block, copy, 0, copy.Length);
        sentBlocks += n;
        return copy;
    }

    internal int Level()
    {
        if (replay != null)
        {
            while (consumed < blocks && (consumed + 1) * 40 <= replayClock.ElapsedMilliseconds)
            {
                var data = new byte[block];
                int count = replay.Read(data, 0, block);
                var samples = buffer + consumed * block;
                Marshal.Copy(data, 0, samples, count);
                Observe(samples);
                consumed++;
            }
            return level;
        }
        while (consumed < prepared && (Marshal.ReadInt32(header + consumed * length, flagsOffset) & 1) != 0)
        {
            Observe(buffer + consumed * block);
            consumed++;
        }
        return level;
    }
    internal MemoryStream Finish()
    {
        if (replay == null)
            Check(waveInReset(device));
        int n = replay == null ? 0 : consumed * block;
        for (int i = 0; i < prepared; i++)
        {
            int bytes = Marshal.ReadInt32(header + i * length, IntPtr.Size + 4) & ~1;
            n += bytes;
            if (bytes != block)
                break;
        }
        return Encode(n);
    }

    // Copy completed audio on the UI thread so background recognition never
    // touches a released waveIn buffer. Ignore long idle gaps in hands-free.
    internal MemoryStream Snapshot()
    {
        return Encode(consumed * block);
    }
    MemoryStream Encode(int n)
    {
        int offset = Math.Max(phraseStart, first) * block;
        if (n - offset >= 6400)
            n -= offset;
        else
            throw new Exception("Speech was too short.");
        if (n < 6400 || n > capacity)
            throw new Exception("Hold the button while speaking.");
        return EncodePcm(buffer + offset, n);
    }

    // Keep one exact WAV buffer: the UI thread snapshots the native recording
    // before reuse, then normalizes PCM in place and leaves both pads zero.
    internal static MemoryStream EncodePcm(IntPtr source, int n)
    {
        if (n < 6400 || n > capacity || (n & 1) != 0)
            throw new ArgumentOutOfRangeException("n", "Expected complete PCM16 samples within microphone capacity.");
        const int headerBytes = 44, leadingQuiet = 3200;
        int padded = Math.Max(48000, n + 9600);
        var wave = new byte[headerBytes + padded];
        int start = headerBytes + leadingQuiet;
        int end = start + n;
        Marshal.Copy(source, wave, start, n);

        int peak = 0;
        for (int i = start; i < end; i += 2)
        {
            int sample = (short)(wave[i] | wave[i + 1] << 8);
            peak = Math.Max(peak, Math.Abs(sample));
        }
        if (peak < 90)
            throw new Exception("No microphone signal. Check Settings and mute.");
        double gain = Math.Min(15, 26000.0 / peak);
        for (int i = start; i < end; i += 2)
        {
            int sample = (short)(wave[i] | wave[i + 1] << 8);
            short normalized = (short)(sample * gain);
            wave[i] = unchecked((byte)normalized);
            wave[i + 1] = unchecked((byte)(normalized >> 8));
        }

        var stream = new MemoryStream(wave, 0, wave.Length, true, true);
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + padded);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(16000);
            writer.Write(32000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(padded);
        }
        stream.Position = 0;
        return stream;
    }
    internal static string EncodeWaveBase64(MemoryStream wave)
    {
        ArraySegment<byte> buffer;
        return wave.TryGetBuffer(out buffer)
            ? Convert.ToBase64String(buffer.Array, buffer.Offset, buffer.Count)
            : Convert.ToBase64String(wave.ToArray());
    }

    public void Dispose()
    {
        if (replay != null) replay.Dispose();
        if (device != IntPtr.Zero)
        {
            waveInReset(device);
            for (int i = 0; i < prepared; i++)
                waveInUnprepareHeader(device, header + i * length, length);
            waveInClose(device);
            device = IntPtr.Zero;
        }
        Marshal.FreeHGlobal(header);
        Marshal.FreeHGlobal(buffer);
        header = buffer = IntPtr.Zero;
    }
    static readonly string Folder = Path.Combine(Native.Data, "voice");
    static readonly string Cli = Path.Combine(Folder, "whisper-cli.exe");
    internal static string Language = "en";
    internal static bool Multilingual { get { return File.Exists(Path.Combine(Folder, "base.bin")) && File.Exists(Cli); } }
    internal static bool Installed
    {
        get {
            return Language == "en" ? File.Exists(Cli) && File.Exists(Path.Combine(Folder, "base.en.bin")) : Multilingual;
        }
    }
    internal static string DecodePreview(Stream audio)
    {
        return DecodeClip(audio, " -ac 384 -bs 1 -bo 1", 2);
    }
    internal static string Decode(Stream audio)
    {
        // Whisper normally encodes 30 s even for a two-second request.
        // Keep at least 7.68 s and pad longer phrases by three seconds.
        int frames = (int)((audio.Length - 44 + 639) / 640);
        int context = Math.Max(384, ((frames + 150 + 31) / 32) * 32);
        if (context < 1500 && audio.CanSeek)
        {
            var fast = DecodeClip(audio, " -ac " + context + " -bs 1 -bo 1");
            if (fast.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(fast,
                @"(.{10,})\s*\1", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return fast;
            audio.Position = 0;
        }
        return DecodeClip(audio, "");
    }

    static string DecodeClip(Stream audio, string settings, int threads = 4)
    {
        using (var proc = new Process())
        {
            proc.StartInfo = new ProcessStartInfo(
                Cli, "-m " + (Language == "en" ? "base.en.bin" : "base.bin") + " -l " + Language + " -nt -np -nf -t " + threads + settings + " -otxt -f -") { WorkingDirectory = Folder,
                                                                           CreateNoWindow = true,
                                                                           UseShellExecute = false,
                                                                           RedirectStandardInput = true,
                                                                           RedirectStandardOutput = true,
                                                                           RedirectStandardError = true,
                                                                           StandardOutputEncoding = Encoding.UTF8 };
            proc.Start();
            var result = proc.StandardOutput.ReadToEndAsync();
            proc.BeginErrorReadLine();
            audio.CopyTo(proc.StandardInput.BaseStream);
            proc.StandardInput.Close();
            if (!proc.WaitForExit(45000))
            {
                proc.Kill();
                throw new Exception("Speech recognition timed out.");
            }
            if (proc.ExitCode != 0)
                throw new Exception("Whisper could not read this audio.");
            string value = result.Result.Trim();
            if (value.StartsWith("[") || value.StartsWith("("))
                return "";
            return value;
        }
    }
}
}
