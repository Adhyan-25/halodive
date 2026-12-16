using System;
using System.Speech.Synthesis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Halodive
{
sealed partial class Desktop
{
    bool handsFree;
    long listenUntil, resumeAt;
    bool boundPhrase;

    void ToggleSession()
    {
        if (handsFree)
        {
            Stop();
            Status("Listening ended");
            return;
        }
        if (process != null || finishingVoice || talking || !Get<Grid>("Home").IsVisible)
            return;
        if (MessageBox.Show(w,
                            "Listen on this microphone for up to five minutes? Nearby speech can launch supported " +
                            "apps or scroll immediately. Other actions and sharing a window still ask first.\n\nSay " +
                            "“stop listening” between tasks, click End voice, or press Esc twice.",
                            "Hands-free voice", MessageBoxButton.YesNo, MessageBoxImage.Question,
                            MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        handsFree = true;
        listenUntil = clock.ElapsedMilliseconds + 300000;
        resumeAt = 0;
        Btn("Session").Content = "End voice";
        Btn("Session").Background = Brushes.Firebrick;
        Btn("Session").Foreground = Brushes.White;
        tray.Text = "Halodive · Hands-free enabled";
        w.Title = "Halodive · Hands-free enabled";
        Status("Hands-free on");
    }

    void EndSession()
    {
        if (!handsFree)
            return;
        handsFree = false;
        Btn("Session").Content = "Hands-free";
        Btn("Session").ClearValue(Control.BackgroundProperty);
        Btn("Session").ClearValue(Control.ForegroundProperty);
        tray.Text = "Halodive";
        w.Title = "Halodive";
    }

    void SessionTick()
    {
        if (driveOrigin != null && process != null)
        {
            int[] point = Native.Cursor();
            if (Math.Abs(point[0] - driveOrigin[0]) > 12 || Math.Abs(point[1] - driveOrigin[1]) > 12)
            {
                driveOrigin = null;
                Stop();
                Log("Paused", "Mouse moved during planning. Submit again to resume.");
                return;
            }
        }
        if (!handsFree)
            return;
        long now = clock.ElapsedMilliseconds;
        if (now >= listenUntil || !w.IsVisible || w.WindowState == WindowState.Minimized)
        {
            Stop();
            Status("Listening ended");
            return;
        }
        if (process != null || finishingVoice)
            return;
        if (talking && mic != null)
        {
            if (!boundPhrase && mic.HasVoice)
            {
                boundPhrase = true;
                if (targets.SelectedIndex == 0)
                {
                    spokenTarget = Native.Foreground() ?? (w.IsActive ? recentWindow : null) ?? new Target();
                }
                voicePoint = Native.Cursor();
            }
            if (!mic.HasVoice && now - voiceStart > 28000)
            {
                mic.Dispose();
                mic = null;
                talking = false;
                Get<ProgressBar>("Level").Visibility = Visibility.Collapsed;
            }
            return;
        }
        if (now < resumeAt || (speaker != null && speaker.State == SynthesizerState.Speaking))
            return;
        boundPhrase = false;
        StartVoice(false);
    }
}
}
