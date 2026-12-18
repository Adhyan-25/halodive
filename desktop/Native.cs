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
using UIA = System.Windows.Automation;
using Point = System.Drawing.Point;

[assembly:AssemblyTitle("Halodive")]
[assembly:AssemblyVersion("0.0.1.0")]

namespace Halodive
{
sealed class Target
{
    public long Handle;
    public int Pid;
    public string App = "";
    public string Title = "Active window";
    public long Started;
    public override string ToString()
    {
        return Title;
    }
    public void Validate()
    {
        uint pid;
        if (Handle == 0 || Native.GetWindowThreadProcessId(new IntPtr(Handle), out pid) == 0 || pid != Pid)
            throw new InvalidOperationException("Choose a window again.");
        using (var process = Process.GetProcessById(Pid))
            if (process.StartTime.ToFileTimeUtc() != Started)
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
    delegate bool VisitWindow(IntPtr hwnd, IntPtr state);
    [DllImport("user32.dll")]
    static extern bool EnumWindows(VisitWindow visit, IntPtr state);
    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);
    internal static System.Collections.Generic.List<Target> VisibleWindows()
    {
        var windows = new System.Collections.Generic.List<Target>();
        EnumWindows((h, state) => {
            if (IsWindowVisible(h))
            {
                var target = DescribeWindow(h);
                if (target != null) windows.Add(target);
            }
            return true;
        }, IntPtr.Zero);
        return windows;
    }
    internal static Target Foreground()
    {
        return DescribeWindow(GetForegroundWindow());
    }
    static Target DescribeWindow(IntPtr h)
    {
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
    [DllImport("user32.dll")]
    static extern bool GetClientRect(IntPtr h, out System.Drawing.Rectangle rect);
    internal static System.Drawing.Size SharedSize(Target target)
    {
        target.Validate();
        var h = new IntPtr(target.Handle);
        System.Drawing.Rectangle rect;
        if (!IsWindowVisible(h) || IsIconic(h) || !GetClientRect(h, out rect))
            throw new InvalidOperationException("Restore the shared window.");
        return rect.Size;
    }

    internal static string Snapshot(Target target)
    {
        var size = SharedSize(target);
        return Capture(target, size.Width, size.Height);
    }

    static readonly ImageCodecInfo FrameCodec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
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
            double scale = Math.Min(1.0, 768.0 / Math.Max(w, h));
            using (var frame = new Bitmap(full, Math.Max(1, (int)(w * scale)), Math.Max(1, (int)(h * scale)))) using (
                var buffer = new MemoryStream())
            {
                using (var settings = new EncoderParameters(1))
                {
                    settings.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 58L);
                    frame.Save(buffer, FrameCodec, settings);
                }
                return Convert.ToBase64String(buffer.ToArray());
            }
        }
    }
    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    static bool MatchesApp(Target t, string name)
    {
        if (String.Equals(t.App, name, StringComparison.OrdinalIgnoreCase)) return true;
        if (name == "calc")
            return t.App.Equals("CalculatorApp", StringComparison.OrdinalIgnoreCase) ||
                   t.App.Equals("Calculator", StringComparison.OrdinalIgnoreCase) ||
                   (t.App == "ApplicationFrameHost" && t.Title.EndsWith("  ·  Calculator"));
        return false;
    }

    internal static async Task<Target> FocusTarget(Target t, Func<bool> cancelled, bool allowBackground = false,
                                                    bool addressBar = false)
    {
        t.Validate();
        IntPtr h = new IntPtr(t.Handle);
        if (IsIconic(h))
        {
            ShowWindowAsync(h, 9);
            await Task.Delay(150);
        }
        if (cancelled()) throw new OperationCanceledException();
        SetForegroundWindow(h);
        for (int i = 0; i < 10 && GetForegroundWindow() != h; i++) await Task.Delay(25);
        // A browser's top-level window can exist before it accepts activation.
        // Request activation through its own UIA provider once, and still
        // require the original HWND in the foreground before sending input.
        if (!allowBackground && !cancelled() && GetForegroundWindow() != h)
        {
            t.Validate();
            try
            {
                var element = System.Windows.Automation.AutomationElement.FromHandle(h);
                if (element.Current.ProcessId == t.Pid && element.Current.NativeWindowHandle == h.ToInt32())
                {
                    // The Chrome frame itself may not be focusable. Only try the native
                    // omnibox for an approved address, never a web page's edit control.
                    UIA.AutomationElement bar = null;
                    if (addressBar)
                    {
                        bar = await Task.Run(() => element.FindFirst(UIA.TreeScope.Descendants,
                            new UIA.AndCondition(
                                new UIA.PropertyCondition(UIA.AutomationElement.ClassNameProperty, "OmniboxViewViews"),
                                new UIA.PropertyCondition(UIA.AutomationElement.ProcessIdProperty, t.Pid),
                                new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.Edit),
                                new UIA.PropertyCondition(UIA.AutomationElement.IsOffscreenProperty, false))));
                        t.Validate();
                        if (cancelled()) throw new OperationCanceledException();
                    }
                    (bar ?? element).SetFocus();
                }
            }
            catch (System.Windows.Automation.ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            catch (COMException) { }
            for (int i = 0; i < 24 && GetForegroundWindow() != h && !cancelled(); i++)
            {
                if (i % 8 == 0) { t.Validate(); SetForegroundWindow(h); }
                await Task.Delay(25);
            }
        }
        t.Validate();
        if (cancelled()) throw new OperationCanceledException();
        if (GetForegroundWindow() == h) return t;
        // Windows can refuse focus to a background voice assistant. Keep the
        // verified window as the Live view target only if it is still visible.
        // Drive and address-bar input independently require foreground focus.
        if (allowBackground && IsWindowVisible(h) && !IsIconic(h))
        {
            var current = DescribeWindow(h);
            if (current != null && current.Pid == t.Pid && current.Started == t.Started &&
                current.App == t.App && (current.App != "ApplicationFrameHost" || current.Title == t.Title))
                return current;
        }
        throw new Exception("Windows prevented switching to " + t.App + ". Select the window and try again.");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);

    static IntPtr ActiveEditor(Target target)
    {
        // The WinUI frame can appear before Notepad loads its document.
        IntPtr window = new IntPtr(target.Handle);
        IntPtr box = IntPtr.Zero;
        while ((box = FindWindowEx(window, box, "NotepadTextBox", null)) != IntPtr.Zero)
            if (IsWindowVisible(box)) break;
        IntPtr editor = box == IntPtr.Zero ? FindWindowEx(window, IntPtr.Zero, "Edit", null)
            : FindWindowEx(box, IntPtr.Zero, "RichEditD2DPT", null);
        uint pid;
        return editor != IntPtr.Zero && IsWindowVisible(editor) &&
            GetWindowThreadProcessId(editor, out pid) != 0 && pid == target.Pid ? editor : IntPtr.Zero;
    }

    internal static System.Collections.Generic.Dictionary<long, IntPtr> OpenEditors()
    {
        return VisibleWindows().Where(t => MatchesApp(t, "notepad"))
            .ToDictionary(t => t.Handle, ActiveEditor);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo
    {
        public IntPtr ExitStatus, Peb, Affinity, Priority, Pid, ParentPid;
    }
    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int infoClass, out ProcessInfo info, int size, out int length);

    // Packaged Notepad can keep its launcher alive without a window and
    // create the editor in a separate child with the same executable.
    static bool LaunchedWindow(Target target, string name, int launchedPid,
                               System.Collections.Generic.Dictionary<long, IntPtr> editors)
    {
        if (!MatchesApp(target, name)) return false;
        var editor = IntPtr.Zero;
        if (name.Equals("notepad", StringComparison.OrdinalIgnoreCase))
        {
            editor = ActiveEditor(target);
            if (editor == IntPtr.Zero || (editors != null && editors.ContainsValue(editor))) return false;
        }
        if (launchedPid == 0 || target.Pid == launchedPid) return true;
        if (!name.Equals("notepad", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using (var parent = Process.GetProcessById(launchedPid))
            using (var child = Process.GetProcessById(target.Pid))
            {
                ProcessInfo info;
                int length;
                if (child.StartTime.ToFileTimeUtc() != target.Started ||
                    !String.Equals(parent.MainModule.FileName, child.MainModule.FileName, StringComparison.OrdinalIgnoreCase))
                    return false;
                // An existing packaged editor can receive a new tab from a
                // second launcher. Only follow a changed editor in the same
                // verified frame. Windows may keep the browser in front.
                IntPtr before;
                if (editors != null && editors.TryGetValue(target.Handle, out before) &&
                    before != IntPtr.Zero && before != editor && child.StartTime < parent.StartTime) return true;
                return NtQueryInformationProcess(child.Handle, 0, out info, Marshal.SizeOf(typeof(ProcessInfo)), out length) == 0 &&
                    info.ParentPid.ToInt64() == launchedPid && child.StartTime >= parent.StartTime;
            }
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (ArgumentException) { return false; }
    }

    internal static async Task<Target> SwitchWindow(string name, bool wait, Func<bool> cancelled, int launchedPid = 0,
                                                     bool allowBackground = false,
                                                     System.Collections.Generic.Dictionary<long, IntPtr> editors = null)
    {
        for (int i = 0; i < (wait ? 120 : 1); i++)
        {
            if (launchedPid != 0)
            {
                try { using (var launched = Process.GetProcessById(launchedPid))
                    if (launched.HasExited) launchedPid = 0; }
                catch (ArgumentException) { launchedPid = 0; }
            }
            if (cancelled())
                throw new OperationCanceledException();
            var current = Foreground();
              if (current != null && LaunchedWindow(current, name, launchedPid, editors))
                return current;
            if (!wait || (i >= 4 && i % 4 == 0))
            {
                  var matches = VisibleWindows().FindAll(t => LaunchedWindow(t, name, launchedPid, editors));
                if (matches.Count == 1)
                {
                    try { return await FocusTarget(matches[0], cancelled, allowBackground); }
                    catch (Exception) { if (!wait || i >= 24 || cancelled()) throw; }
                }
            }
            if (!wait)
                break;
            await Task.Delay(80);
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

    static int VerifyPackage()
    {
        try
        {
            using (var stream = Resource("shell"))
            {
                var shell = (Window)XamlReader.Load(stream);
                if (shell.FindName("Prompt") != null || !(shell.FindName("Talk") is Button) ||
                    !(shell.FindName("Feed") is ScrollViewer))
                    throw new InvalidDataException("Missing chat controls.");
            }
            using (var stream = Resource("engine"))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                foreach (string name in new[] { "python.exe", "python313._pth", "dive.py", "agent.py", "glance.py", "realtime.py", "warm_voice.py",
                                                "decider.py", "halodive-windows.exe", "halodive/__init__.py",
                                                "packages/websockets/__init__.py" })
                {
                    var entry = zip.GetEntry(name);
                    if (entry == null || entry.Length == 0)
                        throw new InvalidDataException("Missing runtime file: " + name);
                }
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);

    static void RequestWorkspace(EventWaitHandle reopen)
    {
        using (var self = Process.GetCurrentProcess())
        {
            foreach (var other in Process.GetProcessesByName(self.ProcessName))
            using (other)
            {
                try
                {
                    if (other.Id != self.Id && other.SessionId == self.SessionId &&
                        String.Equals(other.MainModule.FileName, self.MainModule.FileName, StringComparison.OrdinalIgnoreCase))
                        AllowSetForegroundWindow(other.Id);
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        reopen.Set();
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--halo")
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            Environment.ExitCode = Desktop.HaloPrompt();
            return;
        }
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
        if (args.Length == 1 && args[0] == "--verify-package")
        {
            Environment.ExitCode = VerifyPackage();
            return;
        }
        if (args.Length == 2 && args[0] == "--finish-update")
        {
            Desktop.FinishUpdate(args[1]);
            return;
        }
        bool first;
        using (var reopen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Halodive.ShowWorkspace"))
        using (var one = new Mutex(true, @"Local\Halodive.Desktop", out first))
        {
            try
            {
                if (!first)
                {
                    if (args.Length == 0) RequestWorkspace(reopen);
                    return;
                }
                SetProcessDpiAwarenessContext(new IntPtr(-4));
                var app = new Application();
                Window shell;
                using (var stream = Resource("shell")) shell = (Window)XamlReader.Load(stream);
                var main = new Desktop(shell, Unpack(), args.Length == 0);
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
                else if (args.Length == 1 && args[0] == "--compact") main.EnableCompact();
                var watch = ThreadPool.RegisterWaitForSingleObject(reopen, delegate(object state, bool timeout)
                {
                    if (!shell.Dispatcher.HasShutdownStarted)
                        shell.Dispatcher.BeginInvoke(new Action(main.Show));
                }, null, Timeout.Infinite, false);
                try { app.Run(shell); }
                finally { watch.Unregister(null); }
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
