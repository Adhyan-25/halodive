// Compile with desktop/Microphone.cs; replay only, no mic/model/network.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Halodive;

namespace Halodive
{
    static class Native { internal const string Data = "."; }
    sealed partial class Desktop { readonly string root = "."; }
}

static class SpeechWaveCheck
{
    static MemoryStream Legacy(IntPtr source, int n)
    {
        var pcm = new byte[n];
        Marshal.Copy(source, pcm, 0, n);
        int peak = 0;
        for (int i = 0; i < n; i += 2)
            peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(pcm, i)));
        if (peak < 90) throw new Exception("No microphone signal. Check Settings and mute.");
        double gain = Math.Min(15, 26000.0 / peak);
        int padded = Math.Max(48000, n + 9600);
        var stream = new MemoryStream();
        {
            using (var writer = new BinaryWriter(stream, Encoding.ASCII, true))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + padded);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((short)1); writer.Write((short)1);
                writer.Write(16000); writer.Write(32000);
                writer.Write((short)2); writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(padded);
                writer.Write(new byte[3200]);
                for (int i = 0; i < n; i += 2)
                    writer.Write((short)(BitConverter.ToInt16(pcm, i) * gain));
                writer.Write(new byte[padded - n - 3200]);
            }
            stream.Position = 0;
            return stream;
        }
    }

    static void Check(short[] samples, int n)
    {
        byte[] pcm = new byte[n];
        for (int i = 0; i < n / 2; i++)
        {
            short sample = samples[i % samples.Length];
            pcm[i * 2] = unchecked((byte)sample);
            pcm[i * 2 + 1] = unchecked((byte)(sample >> 8));
        }
        var address = Marshal.AllocHGlobal(n);
        try
        {
            Marshal.Copy(pcm, 0, address, n);
            using (var actual = Microphone.EncodePcm(address, n))
            {
                using (var old = Legacy(address, n))
                {
                    if (actual.Position != old.Position || actual.Position != 0 || actual.Length != old.Length ||
                        actual.Length != 44 + Math.Max(48000, n + 9600) || !old.ToArray().SequenceEqual(actual.ToArray()))
                        throw new Exception("WAV bytes, position, or length differ at " + n);
                    var expected = Convert.ToBase64String(old.ToArray());
                    var surrounded = Enumerable.Repeat((byte)0xAD, checked((int)actual.Length + 10)).ToArray();
                    Buffer.BlockCopy(actual.ToArray(), 0, surrounded, 5, (int)actual.Length);
                    actual.Position = 5;
                    if (Microphone.EncodeWaveBase64(actual) != expected || actual.Position != 5)
                        throw new Exception("Pipe logical bytes or position differ at " + n);
                    foreach (bool visible in new[] { true, false })
                    using (var sub = new MemoryStream(surrounded, 5, (int)actual.Length, false, visible))
                    {
                        sub.Position = 3;
                        if (Microphone.EncodeWaveBase64(sub) != expected || sub.Position != 3)
                            throw new Exception("Pipe offset or opaque-buffer path differs at " + n);
                    }
                }
            }
        }
        finally { Marshal.FreeHGlobal(address); }
    }

    static string Failure(Func<MemoryStream> encode)
    {
        try { using (encode()) return "no failure"; }
        catch (Exception e) { return e.GetType().Name + ":" + e.Message; }
    }

    static double Timed(Action work)
    {
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) work();
        return timer.Elapsed.TotalMilliseconds / 20;
    }

    static void Compare(string label, Action old, Action next)
    {
        for (int i = 0; i < 4; i++) { old(); next(); }
        var first = new double[9]; var second = new double[9];
        for (int i = 0; i < 9; i++)
        {
            if ((i & 1) == 0) { first[i] = Timed(old); second[i] = Timed(next); }
            else { second[i] = Timed(next); first[i] = Timed(old); }
        }
        Array.Sort(first); Array.Sort(second);
        Console.WriteLine("{0}: {1:F4} -> {2:F4} ms warm median (9 x 20)", label, first[4], second[4]);
    }

    static void Main(string[] args)
    {
        short[] edge = {Int16.MinValue, -24001, -129, -1, 0, 1, 255, 256, 799, 26001, Int16.MaxValue};
        short[] quiet = {-90, -1, 0, 1, 29, 90};
        foreach (int n in new[] {6400, 38398, 38400, 38402, 64000, 320000, 1024000})
        {
            Check(edge, n);
            Check(quiet, n);
        }
        var rejected = false;
        var silent = Marshal.AllocHGlobal(6400);
        try
        {
            Marshal.Copy(new byte[6400],0,silent,6400);
            Marshal.Copy(new byte[]{89,0},0,silent,2);
            string oldFailure = Failure(() => Legacy(silent, 6400));
            rejected = oldFailure.Contains("No microphone signal") &&
                       oldFailure == Failure(() => Microphone.EncodePcm(silent, 6400));
            foreach (int n in new[] { 0, 6398, 6401, 1024002 })
                if (!Failure(() => Microphone.EncodePcm(silent, n)).StartsWith("ArgumentOutOfRangeException:"))
                    throw new Exception("Malformed PCM was not rejected before reading " + n);
        }
        finally { Marshal.FreeHGlobal(silent); }
        if (!rejected) throw new Exception("Silent PCM was not rejected");
        Console.WriteLine("WAV/pipe parity, clipping, offset, quiet, and bounds passed.");
        if (args.Length != 1 || args[0] != "--bench") return;
        foreach (int n in new[] { 64000, 320000, 960000 })
        {
            var ptr = Marshal.AllocHGlobal(n);
            try
            {
                var pcm = new byte[n];
                for (int i = 0; i < n / 2; ++i)
                {
                    short sample = edge[i % edge.Length];
                    pcm[i * 2] = unchecked((byte)sample);
                    pcm[i * 2 + 1] = unchecked((byte)(sample >> 8));
                }
                Marshal.Copy(pcm, 0, ptr, n);
                Compare(n + " PCM bytes, WAV preparation",
                        () => { using (Legacy(ptr,n)) {} },
                        () => { using (Microphone.EncodePcm(ptr,n)) {} });
                using (var stream = Microphone.EncodePcm(ptr,n))
                    Compare(n + " PCM bytes, base64 preparation",
                            () => GC.KeepAlive(Convert.ToBase64String(stream.ToArray())),
                            () => GC.KeepAlive(Microphone.EncodeWaveBase64(stream)));
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
    }
}
