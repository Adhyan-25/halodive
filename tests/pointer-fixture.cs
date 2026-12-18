using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

// Disposable target for manual pointer-coordinate checks. It never sends input.
internal static class PointerFixture
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [STAThread]
    private static void Main(string[] args)
    {
        int timeoutSeconds = 120;
        bool stable = args.Length > 1 && String.Equals(args[1], "stable", StringComparison.OrdinalIgnoreCase);
        if (args.Length > 0 && (!int.TryParse(args[0], out timeoutSeconds) || timeoutSeconds < 1))
        {
            Console.Error.WriteLine("Usage: pointer-fixture.exe [timeout-seconds] [stable]");
            Environment.Exit(2);
        }

        // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2; call before creating Forms controls.
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var form = new FixtureForm(timeoutSeconds, stable);
        Application.Run(form);
    }

    private sealed class FixtureForm : Form
    {
        private readonly Label status;
        private readonly Timer timeout;
        private readonly bool stable;
        private bool closing;

        public FixtureForm(int timeoutSeconds, bool stableMode)
        {
            stable = stableMode;
            Text = "Halodive Pointer Fixture (disposable)";
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(520, 320);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(248, 249, 251);

            var heading = new Label
            {
                Text = "Pointer test target",
                Font = new Font("Segoe UI", 18, FontStyle.Bold),
                ForeColor = Color.FromArgb(32, 38, 48),
                Location = new Point(28, 24),
                AutoSize = true
            };
            var instructions = new Label
            {
                Text = "Click, drag, or scroll inside this harmless window.\r\nCoordinates below are relative to the client area.",
                Font = new Font("Segoe UI", 10),
                ForeColor = Color.FromArgb(80, 88, 100),
                Location = new Point(30, 68),
                Size = new Size(450, 54)
            };
            var target = new Panel
            {
                Name = "PointerTarget",
                Location = new Point(30, 140),
                Size = new Size(460, 145),
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            status = new Label
            {
                Text = "Waiting for pointer input…",
                Font = new Font("Consolas", 10),
                ForeColor = Color.FromArgb(42, 50, 62),
                Location = new Point(14, 14),
                Size = new Size(430, 115)
            };
            target.Controls.Add(status);
            status.MouseDown += OnMouseDown;
            status.MouseUp += OnMouseUp;
            status.MouseMove += OnMouseMove;
            status.MouseWheel += OnMouseWheel;
            Controls.Add(heading);
            Controls.Add(instructions);
            Controls.Add(target);
            foreach (var label in new[] { heading, instructions })
            {
                label.MouseDown += OnMouseDown;
                label.MouseUp += OnMouseUp;
                label.MouseMove += OnMouseMove;
            }

            MouseDown += OnMouseDown;
            MouseUp += OnMouseUp;
            MouseMove += OnMouseMove;
            MouseWheel += OnMouseWheel;
            target.MouseDown += OnMouseDown;
            target.MouseUp += OnMouseUp;
            target.MouseMove += OnMouseMove;
            target.MouseWheel += OnMouseWheel;

            Shown += delegate
            {
                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(
                    Math.Max(area.Left + 20, Math.Min(area.Right - Width - 20, area.Left + area.Width / 2 + 110)),
                    Math.Max(area.Top + 20, Math.Min(area.Bottom - Height - 20, area.Top + area.Height / 2 - 70)));
                Console.WriteLine("READY hwnd=0x{0:X} bounds={1},{2},{3},{4} client={5},{6}",
                    Handle.ToInt64(), Left, Top, Width, Height, ClientSize.Width, ClientSize.Height);
                Console.WriteLine("Enter a line in this process's stdin or wait {0}s to close. Stable mode: {1}.", timeoutSeconds, stable);
                Console.Out.Flush();
                Task.Run(() =>
                {
                    try { Console.ReadLine(); BeginInvoke((Action)CloseFixture); }
                    catch { }
                });
            };

            timeout = new Timer { Interval = Math.Min(timeoutSeconds, 86400) * 1000 };
            timeout.Tick += delegate { CloseFixture(); };
            timeout.Start();
            FormClosing += delegate { timeout.Stop(); };
        }

        private void Log(string kind, object sender, MouseEventArgs e)
        {
            Control source = sender as Control;
            Point screenPoint = source == null ? Cursor.Position : source.PointToScreen(e.Location);
            Point clientPoint = PointToClient(screenPoint);
            string line = String.Format("{0} x={1} y={2} button={3} clicks={4} delta={5}",
                kind, clientPoint.X, clientPoint.Y, e.Button, e.Clicks, e.Delta);
            if (!stable) status.Text = line + "\r\n" + status.Text;
            Console.WriteLine(line);
            Console.Out.Flush();
        }

        private void OnMouseDown(object sender, MouseEventArgs e) { Log("DOWN", sender, e); }
        private void OnMouseUp(object sender, MouseEventArgs e) { Log("UP", sender, e); }
        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            Log(e.Button == MouseButtons.None ? "MOVE" : "DRAG", sender, e);
        }
        private void OnMouseWheel(object sender, MouseEventArgs e) { Log("WHEEL", sender, e); }

        private void CloseFixture()
        {
            if (closing) return;
            closing = true;
            Console.WriteLine("CLOSED");
            Console.Out.Flush();
            Close();
        }
    }
}
