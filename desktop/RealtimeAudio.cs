using System;

namespace Halodive
{
// One instance per paid realtime connection. The desktop still observes
// every microphone block, including while the model is working.
sealed class RealtimeAudio
{
    const int BytesPerMs = 32; // 16 kHz, mono PCM16
    const int Tail = 520 * BytesPerMs;
    readonly byte[] lead = new byte[320 * BytesPerMs];
    int length, remaining;

    static bool Quiet(byte[] pcm)
    {
        // Same soft-sound threshold as Microphone.Observe. Check each
        // block independently when a slow dispatcher batches several.
        for (int start = 0; start < pcm.Length; start += 40 * BytesPerMs)
        {
            int end = Math.Min(pcm.Length, start + 40 * BytesPerMs);
            long energy = 0;
            for (int i = start; i < end; i += 2)
            {
                int sample = (short)(pcm[i] | pcm[i+1] << 8);
                energy += sample * sample;
            }
            if (energy > (end - start) / 2 * 32 * 32) return false;
        }
        return true;
    }

    internal byte[] Forward(byte[] pcm, bool speaking)
    {
        if (speaking || !Quiet(pcm))
            remaining = Tail;
        else if (remaining > 0)
            remaining -= pcm.Length;
        else
        {
            int take = Math.Min(pcm.Length, lead.Length);
            int keep = Math.Min(length, lead.Length - take);
            Buffer.BlockCopy(lead, length - keep, lead, 0, keep);
            Buffer.BlockCopy(pcm, pcm.Length - take, lead, keep, take);
            length = keep + take;
            return null;
        }

        // The desktop pipe accepts at most one second in a single packet.
        int prefix = Math.Min(length, 1000 * BytesPerMs - pcm.Length);
        int offset = length - prefix;
        length = 0;
        if (prefix <= 0) return pcm;
        var packet = new byte[prefix + pcm.Length];
        Buffer.BlockCopy(lead, offset, packet, 0, prefix);
        Buffer.BlockCopy(pcm, 0, packet, prefix, pcm.Length);
        return packet;
    }
}
}
