using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Halodive
{
    static class ListeningHaloSmoke
    {
        const int Side = 72;

        [STAThread]
        static int Main()
        {
            try
            {
                var halo = new ListeningHalo { Width = Side, Height = Side };
                var host = new Border { Width = Side, Height = Side, Child = halo };
                var parameters = new HwndSourceParameters("HALODive test") {
                    Width = Side, Height = Side, WindowStyle = unchecked((int)0x80000000)
                };
                var timer = (DispatcherTimer)typeof(ListeningHalo)
                    .GetField("timer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(halo);
                bool motion = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
                using (var source = new HwndSource(parameters))
                {
                    source.RootVisual = host;
                    Pump(100);
                    Require(halo.IsLoaded && halo.Visibility == Visibility.Collapsed && !timer.IsEnabled, "mount starts idle");
                    Require(Painted(Frame(host)) == 0, "idle paints no ring");

                    halo.SetListening(true);
                    Pump(100);
                    Require(halo.IsVisible && timer.IsEnabled == motion, "live timer follows system motion settings");
                    var first = Frame(host);
                    Pump(240);
                    var second = Frame(host);
                    Require(Painted(first) > 30 && Painted(second) > 30, "live ring paints real pixels");
                    int changed = 0;
                    for (int n = 3; n < first.Length; n += 4)
                        if (Math.Abs(first[n] - second[n]) > 8) changed++;
                    Require(motion ? changed > 20 : changed == 0, "pixel motion follows system motion settings");

                    host.Visibility = Visibility.Hidden;
                    Pump(80);
                    Require(!halo.IsVisible && !timer.IsEnabled && Painted(Frame(host)) == 0, "hidden ancestor stops the timer and paint");
                    host.Visibility = Visibility.Visible;
                    Pump(80);
                    Require(halo.IsVisible && timer.IsEnabled == motion && Painted(Frame(host)) > 30, "showing active ring resumes appropriately");

                    halo.SetListening(false);
                    Pump(80);
                    Require(!timer.IsEnabled && halo.Visibility == Visibility.Collapsed && Painted(Frame(host)) == 0, "ending capture clears animation and pixels");

                    halo.SetListening(true);
                    Pump(80);
                    host.Child = null;
                    Pump(80);
                    Require(!halo.IsLoaded && !timer.IsEnabled, "unload stops an active timer");
                    host.Child = halo;
                    Pump(80);
                    Require(halo.IsLoaded && timer.IsEnabled == motion, "re-attach restores appropriate timer state");
                    halo.SetListening(false);
                    Console.WriteLine("ListeningHalo PASS (system motion={0}; significantly changed alpha pixels={1})", motion, changed);
                }
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        static void Pump(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var tick = new DispatcherTimer(DispatcherPriority.ApplicationIdle) {
                Interval = TimeSpan.FromMilliseconds(milliseconds)
            };
            tick.Tick += delegate { tick.Stop(); frame.Continue = false; };
            tick.Start();
            Dispatcher.PushFrame(frame);
        }

        static byte[] Frame(FrameworkElement host)
        {
            host.UpdateLayout();
            var bitmap = new RenderTargetBitmap(Side, Side, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);
            var pixels = new byte[Side * Side * 4];
            bitmap.CopyPixels(pixels, Side * 4, 0);
            return pixels;
        }

        static int Painted(byte[] pixels)
        {
            int count = 0;
            for (int n = 3; n < pixels.Length; n += 4)
                if (pixels[n] > 8) count++;
            return count;
        }

        static void Require(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException(detail);
        }
    }
}
