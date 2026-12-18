using System;
using System.Windows.Threading;

namespace Halodive
{
// A worker can deliver several cumulative transcript snapshots in one dispatcher turn.
// Only the most recent preview is useful; final replies and actions never use this queue.
sealed class RealtimePreview
{
    readonly Dispatcher dispatcher;
    readonly Action<string> present;
    DispatcherOperation scheduled;
    string pending;

    internal RealtimePreview(Dispatcher dispatcher, Action<string> present)
    {
        this.dispatcher = dispatcher;
        this.present = present;
    }

    internal void Offer(string text)
    {
        pending = text;
        if (scheduled != null) return;
        scheduled = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            scheduled = null;
            Flush();
        }));
    }

    internal void BeforeEvent(string kind, bool cancelsActiveCall)
    {
        if (cancelsActiveCall || kind == "stop" || kind == "interrupted" || kind == "listening" || kind == "error")
            Cancel();
        else Flush();
    }

    void Flush()
    {
        string text = pending;
        Cancel();
        if (text != null) present(text);
    }

    internal void Cancel()
    {
        pending = null;
        if (scheduled == null) return;
        scheduled.Abort();
        scheduled = null;
    }
}
}
