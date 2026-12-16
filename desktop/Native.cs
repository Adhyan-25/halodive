using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Markup;
using System.Web.Script.Serialization;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Controls;
using Forms = System.Windows.Forms;
using Ink = System.Windows.Media;
using Point = System.Drawing.Point;

[assembly:AssemblyTitle("Halodive")]
[assembly:AssemblyVersion("0.2.0.0")]

namespace Halodive
{
sealed class Target
{
    public long Handle;
    public int Pid;
    public string App = "";
    public string Title = "Auto · active window when you speak";
    public long Started;
    public override string ToString()
    {
        return Title;
    }
    public void Validate()
    {
        uint pid;
        if (Handle == 0 || Native.GetWindowThreadProcessId(new IntPtr(Handle), out pid) == 0 || pid != Pid ||
            Process.GetProcessById(Pid).StartTime.ToFileTimeUtc() != Started)
            throw new InvalidOperationException("Choose a window again.");
    }
}

static class Native
{
    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr h, StringBuilder text, int length);
    internal static Target Foreground()
    {
        var h = GetForegroundWindow();
        uint pid;
        if (h == IntPtr.Zero || GetWindowThreadProcessId(h, out pid) == 0 || pid == Process.GetCurrentProcess().Id)
            return null;
        try
        {
            using (var p = Process.GetProcessById((int)pid))
            {
                var title = new StringBuilder(512);
                if (GetWindowText(h, title, title.Capacity) == 0)
                    return null;
                return new Target { Handle = h.ToInt64(), Pid = p.Id, Started = p.StartTime.ToFileTimeUtc(),
                                    App = p.ProcessName, Title = p.ProcessName + "  ·  " + title };
            }
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        return null;
    }
    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    internal static extern bool RegisterHotKey(IntPtr h, int id, int mods, int key);
    [DllImport("user32.dll")]
    internal static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr h, IntPtr dc, int flags);
    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out Point p);
    internal static int[] Cursor()
    {
        Point p;
        GetCursorPos(out p);
        return new int[] { p.X, p.Y };
    }
    internal static string Capture(Target target, int w, int h)
    {
        target.Validate();
        if (w < 2 || h < 2 || (long)w * h > 30000000)
            throw new Exception("Resize the window before sharing it.");
        using (var full = new Bitmap(w, h, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(full))
            {
                var dc = g.GetHdc();
                try
                {
                    if (!PrintWindow(new IntPtr(target.Handle), dc, 3))
                        throw new Exception("This window cannot be captured.");
                }
                finally
                {
                    g.ReleaseHdc(dc);
                }
            }
            target.Validate();
            double scale = Math.Min(1.0, 1440.0 / Math.Max(w, h));
            using (var frame = new Bitmap(full, Math.Max(1, (int)(w * scale)), Math.Max(1, (int)(h * scale)))) using (
                var buffer = new MemoryStream())
            {
                frame.Save(buffer, ImageFormat.Jpeg);
                return Convert.ToBase64String(buffer.ToArray());
            }
        }
    }
    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    internal static async Task<Target> SwitchWindow(string name, bool wait, Func<bool> cancelled)
    {
        for (int i = 0; i < (wait ? 40 : 1); i++)
        {
            if (cancelled())
                throw new OperationCanceledException();
            var current = Foreground();
            if (current != null && String.Equals(current.App, name, StringComparison.OrdinalIgnoreCase))
                return current;
            var matches = new System.Collections.Generic.List<Target>();
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                try
                {
                    var h = p.MainWindowHandle;
                    if (h == IntPtr.Zero)
                        continue;
                    matches.Add(new Target { Handle = h.ToInt64(), Pid = p.Id, App = p.ProcessName,
                                             Started = p.StartTime.ToFileTimeUtc(),
                                             Title = p.ProcessName + "  ·  " + p.MainWindowTitle });
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
            }
            if (matches.Count == 1 && (!wait || i >= 6))
            {
                var t = matches[0];
                t.Validate();
                IntPtr h = new IntPtr(t.Handle);
                if (IsIconic(h))
                {
                    ShowWindowAsync(h, 9);
                    await Task.Delay(150);
                }
                if (cancelled())
                    throw new OperationCanceledException();
                SetForegroundWindow(h);
                await Task.Delay(180);
                t.Validate();
                if (GetForegroundWindow() == h)
                    return t;
                throw new Exception("Windows prevented switching to " + name + ". Select it in Window and try again.");
            }
            if (!wait)
                break;
            await Task.Delay(150);
        }
        throw new Exception("Could not identify one active " + name + " window. Select the window and retry.");
    }

    static Window marker;
    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    internal static void ClearMark()
    {
        if (marker != null)
        {
            marker.Close();
            marker = null;
        }
    }
    internal static void Mark(int x, int y, int x2, int y2, string shape, string label)
    {
        ClearMark();
        bool arrow = shape == "arrow", box = shape == "highlight";
        if (!arrow && !box)
        {
            x -= 24;
            y -= 24;
            x2 = x + 48;
            y2 = y + 48;
        }
        int left = Math.Min(x, x2), top = Math.Min(y, y2);
        var screen = Forms.Screen.FromPoint(new Point(x, y)).WorkingArea;
        var overlay = new Window { WindowStyle = WindowStyle.None,
                                   AllowsTransparency = true,
                                   Background = Ink.Brushes.Transparent,
                                   Topmost = true,
                                   ShowActivated = false,
                                   ShowInTaskbar = false,
                                   IsHitTestVisible = false,
                                   ResizeMode = ResizeMode.NoResize,
                                   WindowStartupLocation = WindowStartupLocation.Manual,
                                   Left = screen.Left,
                                   Top = screen.Top };
        marker = overlay;
        var canvas = new Canvas();
        overlay.Content = canvas;
        overlay.SourceInitialized += delegate
        {
            var h = new WindowInteropHelper(overlay).Handle;
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x08000000);
            var matrix = PresentationSource.FromVisual(overlay).CompositionTarget.TransformFromDevice;
            double scale = matrix.M11;
            overlay.Left = screen.Left * scale;
            overlay.Top = screen.Top * scale;
            overlay.Width = screen.Width * scale;
            overlay.Height = screen.Height * scale;
            double l = (left - screen.Left) * scale, t = (top - screen.Top) * scale;
            double width = Math.Max(6, Math.Abs(x2 - x) * scale), height = Math.Max(6, Math.Abs(y2 - y) * scale);
            var purple = new Ink.SolidColorBrush(Ink.Color.FromRgb(117, 78, 250));
            if (arrow)
            {
                double a = (x - screen.Left) * scale, b = (y - screen.Top) * scale, c = (x2 - screen.Left) * scale,
                       d = (y2 - screen.Top) * scale;
                double theta = Math.Atan2(d - b, c - a);
                var line = new System.Windows.Shapes.Polyline { Stroke = purple, StrokeThickness = 5,
                                                                StrokeLineJoin = Ink.PenLineJoin.Round };
                line.Points.Add(new System.Windows.Point(a, b));
                line.Points.Add(new System.Windows.Point(c, d));
                foreach (var delta in new[] { -0.5, 0.5 })
                {
                    line.Points.Add(
                        new System.Windows.Point(c - 18 * Math.Cos(theta + delta), d - 18 * Math.Sin(theta + delta)));
                    line.Points.Add(new System.Windows.Point(c, d));
                }
                canvas.Children.Add(line);
            }
            else
            {
                var ring = new Border { Width = width,
                                        Height = height,
                                        BorderBrush = purple,
                                        BorderThickness = new Thickness(4),
                                        CornerRadius = new CornerRadius(box ? 6 : 30),
                                        Background = new Ink.SolidColorBrush(Ink.Color.FromArgb(32, 117, 78, 250)) };
                Canvas.SetLeft(ring, l);
                Canvas.SetTop(ring, t);
                canvas.Children.Add(ring);
            }
            var tag = new Border { MaxWidth = 320, Background = new Ink.SolidColorBrush(Ink.Color.FromRgb(39, 31, 74)),
                                   CornerRadius = new CornerRadius(9), Padding = new Thickness(13, 9, 13, 9),
                                   Child = new TextBlock { Text = label.Length > 200 ? label.Substring(0, 197) + "…"
                                                                                     : label,
                                                           TextWrapping = TextWrapping.Wrap, FontSize = 15,
                                                           Foreground = Ink.Brushes.White } };
            tag.Measure(new System.Windows.Size(320, Double.PositiveInfinity));
            Canvas.SetLeft(tag, Math.Max(8, Math.Min(l, overlay.Width - tag.DesiredSize.Width - 8)));
            Canvas.SetTop(tag, t + height + tag.DesiredSize.Height + 15 < overlay.Height
                                   ? t + height + 9
                                   : Math.Max(5, t - tag.DesiredSize.Height - 10));
            canvas.Children.Add(tag);
        };
        overlay.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += delegate
        {
            timer.Stop();
            if (marker == overlay)
                ClearMark();
        };
        timer.Start();
    }
    internal static readonly string Data =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Halodive");
    internal static Stream Resource(string name)
    {
        return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
    }
    internal static string Unpack()
    {
        Directory.CreateDirectory(Data);
        using (var stream = Resource("engine")) using (var hash = SHA256.Create())
        {
            string id = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").Substring(0, 20);
            string root = Path.Combine(Data, "runtime-" + id);
            if (Directory.Exists(root))
                return root;
            string temp = Path.Combine(Data, "stage-" + Guid.NewGuid().ToString("N"));
            stream.Position = 0;
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read)) zip.ExtractToDirectory(temp);
            Directory.Move(temp, root);
            return root;
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--verify-voice-lab")
        {
            try
            {
                using (var stream = Resource("shell"))
                {
                    var shell = (Window)XamlReader.Load(stream);
                    if (!(shell.FindName("StartVoiceLab") is System.Windows.Controls.Button))
                        throw new InvalidOperationException("Voice Lab is missing from Settings.");
                }
                Desktop.VerifyVoiceLab();
            }
            catch { Environment.ExitCode = 1; }
            return;
        }
        bool first;
        using (var one = new Mutex(true, @"Local\Halodive.Desktop", out first))
        {
            try
            {
                if (!first)
                {
                    MessageBox.Show("Halodive is already running. Open it from the system tray.");
                    return;
                }
                SetProcessDpiAwarenessContext(new IntPtr(-4));
                var app = new Application();
                Window shell;
                using (var stream = Resource("shell")) shell = (Window)XamlReader.Load(stream);
                var main = new Desktop(shell, Unpack());
                if (args.Length == 2 && args[0] == "--self-test")
                {
                    shell.WindowStartupLocation = WindowStartupLocation.Manual;
                    shell.Left = -30000;
                    shell.Top = -30000;
                    shell.ShowActivated = false;
                    shell.ShowInTaskbar = false;
                    shell.Loaded += delegate
                    {
                        main.SmokeTest(args[1]);
                    };
                }
                app.Run(shell);
            }
            catch (Exception e)
            {
                if (args.Length > 0)
                {
                    File.WriteAllText(Path.Combine(Data, "diagnostic.txt"), e.ToString());
                    Environment.ExitCode = 1;
                }
                else
                    MessageBox.Show(e.Message, "Halodive", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
}
