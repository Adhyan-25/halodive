using System;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Halodive
{
static class RealtimePreviewCheck
{
    [STAThread]
    static int Main()
    {
        var label = new TextBlock();
        int writes = 0, chars = 0;
        var seen = new System.Collections.Generic.List<string>();
        Action<string> show = text => { label.Text = text; writes++; chars += text.Length; seen.Add(text); };
        var dispatcher = Dispatcher.CurrentDispatcher;
#if BASELINE
        // The former Realtime partial handler calls Status for every snapshot.
        Action<string> offer = show;
        Action<string, bool> before = (kind, active) => {};
        Action cancel = () => {};
#else
        var preview = new RealtimePreview(dispatcher, show);
        Action<string> offer = preview.Offer;
        Action<string, bool> before = preview.BeforeEvent;
        Action cancel = preview.Cancel;
#endif
        Action pump = () => dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => {}));

        string expected = "";
        for (int i = 0; i < 96; i++)
        {
            expected += new String('x', 60);
            offer(expected);
        }
        pump();
        Console.WriteLine("96 buffered partials: {0} text writes, {1} UTF-16 units", writes, chars);
        if (label.Text != expected || writes != 1 || chars != expected.Length) return 1;

        offer("A partial with no next event");
        pump();
        if (label.Text != "A partial with no next event") return 2;

        offer("Last partial before final");
        before("reply", false);
        if (label.Text != "Last partial before final") return 3;
        show("Final state");
        pump();
        if (label.Text != "Final state") return 4;

        offer("Stale partial from interrupted stream");
        cancel();
        show("Stopped");
        pump();
        if (label.Text != "Stopped" || seen.Contains("Stale partial from interrupted stream")) return 5;
#if !BASELINE
        preview.Offer("Old connection");
        preview.Cancel();
        var reopened = new RealtimePreview(dispatcher, show);
        reopened.Offer("Reconnected");
        pump();
        if (label.Text != "Reconnected" || seen.Contains("Old connection")) return 6;

        reopened.Offer("Old turn");
        reopened.Cancel();
        reopened.Offer("New turn");
        pump();
        if (label.Text != "New turn" || seen.Contains("Old turn")) return 7;
#endif

#if !BASELINE
        foreach (var kind in new[] { "cancel", "stop", "listening", "interrupted", "error" })
        {
            var stale = "Unpainted before " + kind;
            preview.Offer(stale);
            before(kind, kind == "cancel");
            pump();
            if (seen.Contains(stale)) return 8;
        }
        preview.Offer("Unrelated cancel does not discard");
        before("cancel", false);
        if (label.Text != "Unrelated cancel does not discard") return 9;

        const int turns = 16, burst = 3;
        writes = chars = 0;
        expected = "";
        for (int i = 0; i < turns; i++)
        {
            for (int j = 0; j < burst; j++)
            {
                expected += "frame ";
                offer(expected);
            }
            pump();
            if (label.Text != expected || writes != i + 1) return 10;
        }
        Console.WriteLine("16 spaced three-partial bursts: {0} text writes, {1} UTF-16 units (uncoalesced: 48 writes, 7056 units)", writes, chars);
        if (chars != 2448) return 11;

        writes = 0;
        for (int i = 0; i < turns; i++)
        {
            var lone = "single partial " + i;
            offer(lone);
            pump();
            if (label.Text != lone || writes != i + 1) return 12;
        }
        Console.WriteLine("16 separately arriving partials: all 16 displayed");
#endif
        Console.WriteLine("PASS isolated preview, final/stop ordering, turn reset, cancel, and disconnect/reconnect");
        return 0;
    }
}
}
