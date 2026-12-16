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
[assembly:AssemblyVersion("0.1.2.0")]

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
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int GetWindowText(IntPtr h,StringBuilder text,int length);
    internal static Target Foreground()
    {
        var h=GetForegroundWindow();
        uint pid;
        if(h==IntPtr.Zero || GetWindowThreadProcessId(h,out pid)==0 || pid==Process.GetCurrentProcess().Id)
            return null;
        try {
            using(var p=Process.GetProcessById((int)pid)){
                var title=new StringBuilder(512);
                if(GetWindowText(h,title,title.Capacity)==0)return null;
                return new Target{Handle=h.ToInt64(),Pid=p.Id,Started=p.StartTime.ToFileTimeUtc(),
                    App=p.ProcessName,Title=p.ProcessName+"  ·  "+title};
            }
        }catch(ArgumentException){}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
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
    internal static void Mark(int x, int y)
    {
        var marker = new Window { WindowStyle = WindowStyle.None,
                                  AllowsTransparency = true,
                                  Background = Ink.Brushes.Transparent,
                                  Topmost = true,
                                  ShowActivated = false,
                                  ShowInTaskbar = false,
                                  Width = 54,
                                  Height = 54,
                                  IsHitTestVisible = false,
                                  ResizeMode = ResizeMode.NoResize };
        marker.Content =
            new System.Windows.Shapes.Ellipse { Stroke = Ink.Brushes.MediumPurple, StrokeThickness = 5,
                                                Fill = new Ink.SolidColorBrush(Ink.Color.FromArgb(40, 90, 50, 230)) };
        marker.SourceInitialized += delegate
        {
            var matrix = PresentationSource.FromVisual(marker).CompositionTarget.TransformFromDevice;
            var at = matrix.Transform(new System.Windows.Point(x, y));
            marker.Left = at.X - 27;
            marker.Top = at.Y - 27;
        };
        marker.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += delegate
        {
            timer.Stop();
            marker.Close();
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
