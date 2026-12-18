// Compile with desktop/RealtimeAudio.cs. No audio device or provider is used.
using System;

namespace Halodive
{
static class RealtimeAudioCheck
{
    static void Check(bool ok)
    {
        if (!ok) throw new Exception("PCM boundary check failed");
    }

    static byte[] Block(byte level)
    {
        var pcm = new byte[1280];
        for (int i = 0; i < pcm.Length; i += 2) pcm[i] = level;
        return pcm;
    }

    public static void Main()
    {
        var gate = new RealtimeAudio();
        int sent = 0;
        // Ten seconds, including one second of voice at the five-second mark.
        for (int n = 0; n < 250; n++)
        {
            bool voice = n >= 125 && n < 150;
            var packet = gate.Forward(Block(voice ? (byte)90 : (byte)(n % 30)), voice);
            if (n < 125 || n >= 163) Check(packet == null);
            else
            {
                Check(packet != null && packet.Length == (n == 125 ? 9 : 1) * 1280);
                if (n == 125)
                {
                    for (int j = 0; j < 8; j++) Check(packet[j*1280] == (117+j)%30);
                    Check(packet[8*1280] == 90);
                }
                sent += packet.Length;
            }
        }
        Check(sent == 46*1280);
        Check(gate.Forward(Block(33), false).Length == 9*1280);
        var fresh = new RealtimeAudio();
        Check(fresh.Forward(Block(0), true).Length == 1280);
        var batch = new byte[32000];
        Block(45).CopyTo(batch, 0);
        var backlog = new RealtimeAudio();
        Check(backlog.Forward(Block(0), false) == null);
        Check(backlog.Forward(batch, false).Length == 32000);
        Console.WriteLine("PASS audio bytes sent {0} / 320000", sent);
    }
}
}
