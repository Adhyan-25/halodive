using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Halodive
{
    internal static class ActionHalo
    {
        static HaloWindow current;
        // Layered window creation can take hundreds of milliseconds on some
        // display drivers. A separate STA owns the visual feedback. Never wait
        // for it before acknowledging input or reading the next command.
        static readonly object gate = new object();
        static Dispatcher renderer;
        static bool starting;
        static Action pending;

        static void Queue(Action draw)
        {
            lock (gate)
            {
                if (pending != null) { pending = draw; return; }
                pending = draw;
                if (renderer != null)
                    renderer.BeginInvoke(new Action(RenderLatest));
                else if (!starting)
                {
                    starting = true;
                    var thread = new Thread(RenderLoop) { IsBackground = true, Name = "Halodive cursor feedback" };
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                }
            }
        }

        static void RenderLoop()
        {
            try
            {
                lock (gate) renderer = Dispatcher.CurrentDispatcher;
                RenderLatest();
                Dispatcher.Run();
            }
            finally
            {
                lock (gate) { renderer = null; starting = false; pending = null; }
            }
        }

        static void RenderLatest()
        {
            Action work;
            lock (gate) { work = pending; pending = null; }
            if (work != null) work();
        }

        internal static void Show(int x, int y)
        {
            if (Application.Current == null || Application.Current.Dispatcher == null)
                return;
            Queue(() => Draw(x, y));
        }

        static void Draw(int x, int y)
        {
            try
            {
                CloseCurrent();
                if (!Array.Exists(System.Windows.Forms.Screen.AllScreens, s => s.Bounds.Contains(x, y))) return;
                current = new HaloWindow(x, y);
                current.Show();
            }
            catch
            {
                CloseCurrent();
            }
        }

        internal static void Clear()
        {
            lock (gate)
            {
                if (renderer != null || starting) Queue(CloseCurrent);
            }
        }

        static void CloseCurrent()
        {
            HaloWindow window = current;
            current = null;
            if (window != null)
                window.CloseOverlay();
        }

        sealed class HaloWindow : Window
        {
            const int WsExTransparent = 0x20;
            const int WsExToolWindow = 0x80;
            const int WsExNoActivate = 0x08000000;
            const uint SwpNoActivate = 0x0010;
            const uint SwpShowWindow = 0x0040;
            const int GwlpExStyle = -20;
            const double Duration = 1.15;
            readonly int left, top, width, height;
            readonly double scale;
            readonly Point start, end, control;
            readonly OverlayCanvas canvas;
            readonly DispatcherTimer timer;
            readonly Stopwatch clock = new Stopwatch();
            bool closed;

            [DllImport("user32.dll", SetLastError = true)]
            static extern bool GetCursorPos(out NativePoint point);
            [DllImport("user32.dll", SetLastError = true)]
            static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
            [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
            static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);
            [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
            static extern IntPtr GetWindowLong32(IntPtr hwnd, int index);
            [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
            static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr value);
            [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
            static extern IntPtr SetWindowLong32(IntPtr hwnd, int index, IntPtr value);
            [DllImport("user32.dll")]
            static extern uint GetDpiForWindow(IntPtr hwnd);
            [DllImport("shcore.dll")]
            static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
            [DllImport("user32.dll")]
            static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
            static IntPtr GetExStyle(IntPtr h) { return IntPtr.Size == 8 ? GetWindowLongPtr64(h, (int)GwlpExStyle) : GetWindowLong32(h, (int)GwlpExStyle); }
            static void SetExStyle(IntPtr h, IntPtr value) { if (IntPtr.Size == 8) SetWindowLongPtr64(h, (int)GwlpExStyle, value); else SetWindowLong32(h, (int)GwlpExStyle, value); }

            [StructLayout(LayoutKind.Sequential)]
            struct NativePoint { public int X, Y; }

            internal HaloWindow(int targetX, int targetY)
            {
                NativePoint cursor;
                if (!GetCursorPos(out cursor)) cursor = new NativePoint { X = targetX - 120, Y = targetY - 80 };
                double dx = targetX - cursor.X, dy = targetY - cursor.Y;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                double bend = Math.Min(90.0, distance * 0.14);
                double nx = distance < 1 ? 0 : -dy / distance;
                double ny = distance < 1 ? -1 : dx / distance;
                double margin = Math.Max(44, bend + 34);
                left = (int)Math.Floor(Math.Min(cursor.X, targetX) - margin);
                top = (int)Math.Floor(Math.Min(cursor.Y, targetY) - margin);
                int right = (int)Math.Ceiling(Math.Max(cursor.X, targetX) + margin);
                int bottom = (int)Math.Ceiling(Math.Max(cursor.Y, targetY) + margin);
                width = Math.Max(1, right - left);
                height = Math.Max(1, bottom - top);

                uint dpiX = 96, dpiY = 96;
                IntPtr monitor = MonitorFromPoint(new NativePoint { X = targetX, Y = targetY }, 2);
                if (monitor != IntPtr.Zero) GetDpiForMonitor(monitor, 0, out dpiX, out dpiY);
                if (dpiX < 48 || dpiX > 768) dpiX = 96;
                scale = dpiX / 96.0;
                start = new Point((cursor.X - left) / scale, (cursor.Y - top) / scale);
                end = new Point((targetX - left) / scale, (targetY - top) / scale);
                control = new Point((cursor.X + targetX) / (2.0 * scale) - left / scale + nx * bend / scale,
                                    (cursor.Y + targetY) / (2.0 * scale) - top / scale + ny * bend / scale);

                WindowStyle = WindowStyle.None;
                AllowsTransparency = true;
                Background = Brushes.Transparent;
                ShowInTaskbar = false;
                ShowActivated = false;
                Topmost = true;
                Focusable = false;
                ResizeMode = ResizeMode.NoResize;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Width = width / scale;
                Height = height / scale;
                Left = 0;
                Top = 0;
                Opacity = 0;
                canvas = new OverlayCanvas();
                Content = canvas;
                SourceInitialized += OnSourceInitialized;
                Closed += OnClosed;
                timer = new DispatcherTimer(DispatcherPriority.Render);
                timer.Interval = TimeSpan.FromMilliseconds(16);
                timer.Tick += OnTick;
            }

            void OnSourceInitialized(object sender, EventArgs args)
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                SetExStyle(hwnd, new IntPtr(GetExStyle(hwnd).ToInt64() | WsExTransparent | WsExToolWindow | WsExNoActivate));
                uint dpi = GetDpiForWindow(hwnd);
                double actualScale = dpi == 0 ? scale : dpi / 96.0;
                if (Math.Abs(actualScale - scale) > .01)
                {
                    Width = width / actualScale;
                    Height = height / actualScale;
                }
                SetWindowPos(hwnd, new IntPtr(-1), left, top, width, height, SwpNoActivate | SwpShowWindow);
                Opacity = 1;
                clock.Start();
                timer.Start();
                canvas.InvalidateVisual();
            }

            void OnTick(object sender, EventArgs args)
            {
                if (closed) return;
                if (clock.Elapsed.TotalSeconds >= Duration)
                {
                    CloseOverlay();
                    return;
                }
                canvas.InvalidateVisual();
            }

            void OnClosed(object sender, EventArgs args)
            {
                if (closed) return;
                closed = true;
                timer.Stop();
                if (Object.ReferenceEquals(current, this)) current = null;
            }

            internal void CloseOverlay()
            {
                if (closed) return;
                if (Object.ReferenceEquals(current, this)) current = null;
                closed = true;
                timer.Stop();
                try { Close(); } catch (InvalidOperationException) { }
            }

            sealed class OverlayCanvas : FrameworkElement
            {
                readonly Brush coral = new SolidColorBrush(Color.FromRgb(255, 105, 77));
                readonly Brush gold = new SolidColorBrush(Color.FromRgb(246, 190, 83));
                readonly Brush white = Brushes.White;
                protected override void OnRender(DrawingContext dc)
                {
                    HaloWindow owner = Window.GetWindow(this) as HaloWindow;
                    if (owner == null || owner.closed) return;
                    double t = Math.Max(0, Math.Min(1, owner.clock.Elapsed.TotalSeconds / Duration));
                    double fade = t < .76 ? 1 : Math.Max(0, (1 - t) / .24);
                    dc.PushOpacity(fade);
                    Point p0 = owner.start, p1 = owner.end, c = owner.control;
                    StreamGeometry arc = new StreamGeometry();
                    using (StreamGeometryContext ctx = arc.Open()) { ctx.BeginFigure(p0, false, false); ctx.QuadraticBezierTo(c, p1, true, false); }
                    arc.Freeze();
                    Pen dots = new Pen(new SolidColorBrush(Color.FromArgb(210, 255, 105, 77)), 1.45);
                    dots.DashStyle = new DashStyle(new double[] { 1.0, 5.1 }, 0);
                    dots.StartLineCap = PenLineCap.Round;
                    dots.EndLineCap = PenLineCap.Round;
                    dc.DrawGeometry(null, dots, arc);

                    double pulse = (t * 2.25) % 1.0;
                    double ringRadius = 8 + pulse * 17;
                    Pen ring = new Pen(new SolidColorBrush(Color.FromArgb((byte)(180 * (1 - pulse)), 255, 105, 77)), 1.8);
                    dc.DrawEllipse(null, ring, p1, ringRadius, ringRadius);
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(45, 255, 105, 77)), null, p1, 8, 8);
                    dc.DrawEllipse(gold, null, p1, 2.1, 2.1);

                    double eased = t * t * (3 - 2 * t);
                    Point p = new Point((1 - eased) * (1 - eased) * p0.X + 2 * (1 - eased) * eased * c.X + eased * eased * p1.X,
                                        (1 - eased) * (1 - eased) * p0.Y + 2 * (1 - eased) * eased * c.Y + eased * eased * p1.Y);
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(70, 255, 105, 77)), null, p, 15, 15);
                    dc.DrawEllipse(null, new Pen(gold, 1.5), p, 8.8, 8.8);
                    StreamGeometry pointer = new StreamGeometry();
                    using (StreamGeometryContext ctx = pointer.Open())
                    {
                        ctx.BeginFigure(new Point(p.X - 4.7, p.Y - 10.5), true, true);
                        ctx.LineTo(new Point(p.X + 10.4, p.Y + 6.3), true, false);
                        ctx.LineTo(new Point(p.X + 3.8, p.Y + 6.9), true, false);
                        ctx.LineTo(new Point(p.X + 1.0, p.Y + 12.2), true, false);
                    }
                    pointer.Freeze();
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(100, 92, 34, 21)), null, new Point(p.X + 2, p.Y + 2), 6.8, 8.0);
                    dc.DrawGeometry(coral, new Pen(white, 1.65), pointer);
                    dc.Pop();
                }
            }
        }
    }
}
