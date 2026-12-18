using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;

namespace Halodive
{
// Owned by the WPF dispatcher. Only the actual window read runs off-thread.
// No queue of frames, no disk writes, and no provider calls on a timer.
sealed class WindowFeed
{
    internal readonly Target Window;
    readonly Stopwatch clock;
    string image;
    Size size;
    long started, next;
    int epoch;
    bool closed;
    Task capture;
    TaskCompletionSource<bool> changed = Signal();
    internal Task Changed { get { return changed.Task; } }

    static TaskCompletionSource<bool> Signal()
    {
        return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal WindowFeed(Target window, Stopwatch timer)
    {
        Window = window;
        clock = timer;
    }

    void WakeReaders()
    {
        var prior = changed;
        changed = Signal();
        prior.TrySetResult(true);
    }

    internal void Invalidate(bool close = false)
    {
        closed |= close;
        epoch++;
        image = null;
        next = 0;
        WakeReaders();
    }

    internal void Tick(bool active)
    {
        if (closed || (capture != null && !capture.IsCompleted)) return;
        long now = clock.ElapsedMilliseconds;
        if (now < next && (!active || now - started < 250)) return;
        Start(active ? 250 : 500);
    }

    void Start(int interval)
    {
        long now = clock.ElapsedMilliseconds;
        next = now + interval;
        capture = Collect(epoch, now);
    }

    async Task Collect(int token, long time)
    {
        Size dimensions = Size.Empty;
        string current;
        try
        {
            current = await Task.Run(() =>
            {
                dimensions = Native.SharedSize(Window);
                string value = Native.Capture(Window, dimensions.Width, dimensions.Height);
                return Native.SharedSize(Window) == dimensions ? value : null;
            });
        }
        catch (Exception) { current = null; }
        if (closed || token != epoch) return;
        started = time;
        if (current == null)
        {
            image = null;
            WakeReaders();
            return;
        }
        if (image == current && size == dimensions) return;
        bool replaced = image != null;
        image = current;
        size = dimensions;
        if (replaced) WakeReaders();
    }

    internal async Task<string> Read(int width = 0, int height = 0, bool fresh = false)
    {
        if (closed) throw new OperationCanceledException();
        var current = Native.SharedSize(Window);
        if (width != 0 && (current.Width != width || current.Height != height))
            throw new InvalidOperationException("The shared window was resized. Please repeat the request.");
        if (!fresh && image != null && current == size && clock.ElapsedMilliseconds - started <= 300)
            return image;

        // A verification must observe the window after the decision to act.
        // Join an existing read for planning, but never for verification.
        int token = epoch;
        var pending = capture;
        if (pending != null && !pending.IsCompleted)
        {
            await Wait(pending);
            if (closed || token != epoch) throw new OperationCanceledException();
            if (!fresh && image != null && current == size && clock.ElapsedMilliseconds - started <= 300)
                return image;
        }
        if (capture == null || capture.IsCompleted) Start(250);
        await Wait(capture);
        if (closed || token != epoch) throw new OperationCanceledException();
        if (image == null || size != current || Native.SharedSize(Window) != size)
            throw new InvalidOperationException("Cannot read the shared window. Restore it and try again.");
        return image;
    }

    static async Task Wait(Task task)
    {
        if (!task.IsCompleted && await Task.WhenAny(task, Task.Delay(5000)) != task)
            throw new TimeoutException("The shared window did not respond.");
        await task;
    }

    internal async Task<string> AfterAction(int width, int height, string previous)
    {
        // Poll only after input, including for typed tasks with no Live view
        // timer. Stop when the first changed frame settles or the budget ends.
        long until = clock.ElapsedMilliseconds + 450;
        string last = previous;
        for (int delay = 45; ; delay = Math.Min(delay + 20, 100))
        {
            await Task.Delay(delay);
            var current = await Read(width, height, true);
            if ((current != previous && current == last) || clock.ElapsedMilliseconds >= until)
                return current;
            last = current;
        }
    }
}
}
