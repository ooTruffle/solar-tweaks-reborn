// The installer's window: dark, borderless, in the launcher's colours with the Solar red accent.
// Three pages: options, progress, done. All controls are drawn here (no WinForms chrome).
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static partial class Installer
{
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(13, 15, 19);
        public static readonly Color Card = Color.FromArgb(24, 27, 34);
        public static readonly Color CardHi = Color.FromArgb(31, 35, 44);
        public static readonly Color Border = Color.FromArgb(40, 45, 56);
        public static readonly Color Text = Color.FromArgb(232, 234, 240);
        public static readonly Color Muted = Color.FromArgb(138, 145, 160);
        public static readonly Color Accent = Color.FromArgb(231, 76, 60);
        public static readonly Color AccentHi = Color.FromArgb(242, 98, 82);
        public static readonly Color AccentLo = Color.FromArgb(196, 58, 44);
        public static readonly Color Ok = Color.FromArgb(52, 199, 120);
        public static readonly Color Bad = Color.FromArgb(235, 87, 87);

        public static Font Ui(float size) { return new Font("Segoe UI", size, FontStyle.Regular, GraphicsUnit.Point); }
        public static Font Semi(float size) { return new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Point); }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = radius * 2;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Smooth(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }
    }

    /// <summary>Base for the drawn controls: double-buffered, paints its parent's background.</summary>
    class Drawn : Control
    {
        protected bool Hover, Down;

        public Drawn()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hover = false; Down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    }

    sealed class FlatButton : Drawn
    {
        public bool Primary = true;

        public FlatButton()
        {
            Font = Theme.Semi(10f);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Smooth(g);
            Color fill, edge, text;
            if (Primary)
            {
                fill = !Enabled ? Color.FromArgb(70, Theme.Accent) : Down ? Theme.AccentLo : Hover ? Theme.AccentHi : Theme.Accent;
                edge = fill;
                text = Enabled ? Color.White : Color.FromArgb(150, Color.White);
            }
            else
            {
                fill = Down ? Theme.Card : Hover ? Theme.CardHi : Theme.Card;
                edge = Theme.Border;
                text = Theme.Text;
            }
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = Theme.Round(r, 7))
            using (SolidBrush b = new SolidBrush(fill))
            using (Pen pen = new Pen(edge))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    sealed class Check : Drawn
    {
        bool on = true;
        public event EventHandler Changed;

        public bool Checked
        {
            get { return on; }
            set { on = value; Invalidate(); }
        }

        public Check()
        {
            Font = Theme.Ui(9.5f);
            Height = 24;
        }

        protected override void OnClick(EventArgs e)
        {
            on = !on;
            Invalidate();
            if (Changed != null) Changed(this, EventArgs.Empty);
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Smooth(g);
            RectangleF box = new RectangleF(0.5f, (Height - 18) / 2f, 18, 18);
            using (GraphicsPath p = Theme.Round(box, 5))
            {
                if (on)
                {
                    using (SolidBrush b = new SolidBrush(Hover ? Theme.AccentHi : Theme.Accent)) g.FillPath(b, p);
                    using (Pen tick = new Pen(Color.White, 2f))
                    {
                        tick.StartCap = tick.EndCap = LineCap.Round;
                        tick.LineJoin = LineJoin.Round;
                        g.DrawLines(tick, new[] {
                            new PointF(box.X + 4.5f, box.Y + 9.5f), new PointF(box.X + 7.8f, box.Y + 12.8f), new PointF(box.X + 13.5f, box.Y + 5.8f) });
                    }
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(Hover ? Theme.CardHi : Theme.Card)) g.FillPath(b, p);
                    using (Pen pen = new Pen(Theme.Border, 1.2f)) g.DrawPath(pen, p);
                }
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(26, 0, Width - 26, Height), Hover ? Color.White : Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }
    }

    sealed class Bar : Drawn
    {
        int value;

        public int Value
        {
            get { return value; }
            set { this.value = Math.Max(0, Math.Min(100, value)); Invalidate(); }
        }

        public Bar()
        {
            Cursor = Cursors.Default;
            Height = 6;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Smooth(g);
            RectangleF r = new RectangleF(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Theme.Round(r, (Height - 1) / 2f))
            using (SolidBrush b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
            float w = (Width - 1) * value / 100f;
            if (w >= Height)
            {
                RectangleF f = new RectangleF(0, 0, w, Height - 1);
                using (GraphicsPath p = Theme.Round(f, (Height - 1) / 2f))
                using (LinearGradientBrush b = new LinearGradientBrush(f, Theme.AccentLo, Theme.AccentHi, LinearGradientMode.Horizontal))
                    g.FillPath(b, p);
            }
        }
    }

    /// <summary>A text field look-alike: the install folder and its Change button.</summary>
    sealed class FolderField : Control
    {
        public readonly FlatButton Change = new FlatButton();

        public FolderField()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = Theme.Ui(9.5f);
            Height = 40;
            Change.Primary = false;
            Change.Text = "Change";
            Change.Font = Theme.Ui(9f);
            Controls.Add(Change);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            Change.SetBounds(Width - 84, 6, 78, Height - 12);
            base.OnLayout(e);
        }

        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Smooth(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = Theme.Round(r, 8))
            using (SolidBrush b = new SolidBrush(Theme.Card))
            using (Pen pen = new Pen(Theme.Border))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(12, 0, Width - 104, Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPadding);
        }
    }

    sealed class SetupForm : Form
    {
        const int W = 600, H = 390, Pad = 36, HeaderH = 132;
        readonly Image logo;
        readonly Panel options = new Panel(), working = new Panel(), finished = new Panel();
        readonly FolderField folder = new FolderField();
        readonly Check startMenu = new Check(), desktop = new Check(), launch = new Check();
        readonly FlatButton install = new FlatButton(), close = new FlatButton(), open = new FlatButton();
        readonly Bar bar = new Bar();
        readonly Label status = new Label(), percent = new Label(), doneText = new Label(), error = new Label();
        bool busy, closeHover;
        string installedDir;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public SetupForm(string dir)
        {
            Text = AppName + " setup";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(W, H);
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Ui(9.5f);
            DoubleBuffered = true;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }
            logo = LoadLogo();

            // Options page.
            Page(options);
            Label where = Caption("INSTALL LOCATION", HeaderH + 18);
            folder.Text = string.IsNullOrEmpty(dir) ? DefaultDir : dir;
            folder.SetBounds(Pad, HeaderH + 40, W - 2 * Pad, 40);
            folder.Change.Click += delegate { Browse(); };
            startMenu.Text = "Start menu shortcut";
            startMenu.SetBounds(Pad, HeaderH + 98, 170, 24);
            desktop.Text = "Desktop shortcut";
            desktop.SetBounds(Pad + 190, HeaderH + 98, 150, 24);
            launch.Text = "Open when done";
            launch.SetBounds(Pad + 360, HeaderH + 98, 150, 24);
            Label note = new Label();
            note.Text = "Installs for this Windows user only. No admin needed.\nNeeds Lunar Client installed and signed in.";
            note.ForeColor = Theme.Muted;
            note.Font = Theme.Ui(8.75f);
            note.BackColor = Color.Transparent;
            note.SetBounds(Pad, H - 64, 330, 40);
            error.ForeColor = Theme.Bad;
            error.Font = Theme.Ui(8.75f);
            error.BackColor = Color.Transparent;
            error.SetBounds(Pad, HeaderH + 136, W - 2 * Pad, 36);
            install.Text = "Install";
            install.SetBounds(W - Pad - 136, H - 66, 136, 42);
            install.Click += delegate { StartInstall(); };
            options.Controls.AddRange(new Control[] { where, folder, startMenu, desktop, launch, error, note, install });

            // Progress page.
            Page(working);
            status.Text = "Getting ready…";
            status.ForeColor = Theme.Text;
            status.Font = Theme.Semi(11f);
            status.BackColor = Color.Transparent;
            status.SetBounds(Pad, HeaderH + 44, W - 2 * Pad - 60, 28);
            percent.ForeColor = Theme.Muted;
            percent.TextAlign = ContentAlignment.MiddleRight;
            percent.BackColor = Color.Transparent;
            percent.SetBounds(W - Pad - 60, HeaderH + 44, 60, 28);
            bar.SetBounds(Pad, HeaderH + 82, W - 2 * Pad, 6);
            working.Controls.AddRange(new Control[] { status, percent, bar });

            // Done page.
            Page(finished);
            doneText.ForeColor = Theme.Muted;
            doneText.BackColor = Color.Transparent;
            doneText.Font = Theme.Ui(9.5f);
            doneText.SetBounds(Pad + 52, HeaderH + 62, W - 2 * Pad - 52, 40);
            close.Primary = false;
            close.Text = "Close";
            close.SetBounds(W - Pad - 170 - 12 - 110, H - 66, 110, 42);
            close.Click += delegate { Close(); };
            open.Text = "Open Solar Tweaks";
            open.SetBounds(W - Pad - 170, H - 66, 170, 42);
            open.Click += delegate { Launch(); Close(); };
            finished.Controls.AddRange(new Control[] { doneText, close, open });
            finished.Paint += PaintDone;

            ShowPage(options);
            AcceptButtonLike();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int round = 2; // DWMWCP_ROUND (Windows 11; ignored elsewhere)
                DwmSetWindowAttribute(Handle, 33, ref round, 4);
                int dark = 1; // dark title/border colours where Windows draws any
                DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            }
            catch { }
        }

        static Image LoadLogo()
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"))
                {
                    if (s == null) return null;
                    using (Image src = Image.FromStream(s))
                    {
                        Bitmap b = new Bitmap(144, 144);
                        using (Graphics g = Graphics.FromImage(b))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(src, 0, 0, 144, 144);
                        }
                        return b;
                    }
                }
            }
            catch { return null; }
        }

        void Page(Panel p)
        {
            p.SetBounds(0, 0, W, H);
            p.BackColor = Color.Transparent;
            p.Visible = false;
            p.Paint += delegate (object s, PaintEventArgs e) { PaintChrome(e.Graphics); };
            p.MouseDown += Drag;
            typeof(Panel).InvokeMember("DoubleBuffered", BindingFlags.SetProperty | BindingFlags.Instance | BindingFlags.NonPublic, null, p, new object[] { true });
            Controls.Add(p);
        }

        Label Caption(string text, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = Theme.Muted;
            l.Font = Theme.Semi(8f);
            l.BackColor = Color.Transparent;
            l.SetBounds(Pad, y, 300, 18);
            return l;
        }

        void ShowPage(Panel p)
        {
            foreach (Panel x in new[] { options, working, finished }) x.Visible = x == p;
            p.Invalidate(true);
        }

        void AcceptButtonLike()
        {
            KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape && !busy) Close();
                else if (e.KeyCode == Keys.Enter && options.Visible && install.Enabled) StartInstall();
                else if (e.KeyCode == Keys.Enter && finished.Visible) { Launch(); Close(); }
            };
        }

        // The header (logo, name, version), the close button and the window border, on every page.
        void PaintChrome(Graphics g)
        {
            Theme.Smooth(g);
            Rectangle head = new Rectangle(0, 0, W, HeaderH);
            using (LinearGradientBrush b = new LinearGradientBrush(head, Color.FromArgb(58, 20, 22), Theme.Bg, LinearGradientMode.Vertical))
                g.FillRectangle(b, head);
            // A soft red glow behind the logo.
            using (GraphicsPath glow = new GraphicsPath())
            {
                glow.AddEllipse(-60, -90, 300, 260);
                using (PathGradientBrush pb = new PathGradientBrush(glow))
                {
                    pb.CenterColor = Color.FromArgb(70, Theme.Accent);
                    pb.SurroundColors = new[] { Color.FromArgb(0, Theme.Accent) };
                    g.FillPath(pb, glow);
                }
            }
            if (logo != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(logo, new Rectangle(Pad, 30, 72, 72));
            }
            using (Font title = Theme.Semi(19f))
                TextRenderer.DrawText(g, AppName, title, new Point(Pad + 88, 38), Theme.Text, TextFormatFlags.NoPadding);
            using (Font sub = Theme.Ui(9.5f))
                TextRenderer.DrawText(g, "Version " + Version + "  ·  Cosmetic and QoL tweaks for Lunar Client", sub,
                    new Point(Pad + 90, 76), Theme.Muted, TextFormatFlags.NoPadding);

            // Close (×), drawn; disabled while installing.
            Rectangle x = CloseBox;
            if (closeHover && !busy)
                using (SolidBrush b = new SolidBrush(Color.FromArgb(40, 255, 255, 255))) g.FillEllipse(b, x);
            using (Pen p = new Pen(busy ? Theme.Border : closeHover ? Color.White : Theme.Muted, 1.6f))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                int c = 5;
                g.DrawLine(p, x.Left + x.Width / 2 - c, x.Top + x.Height / 2 - c, x.Left + x.Width / 2 + c, x.Top + x.Height / 2 + c);
                g.DrawLine(p, x.Left + x.Width / 2 + c, x.Top + x.Height / 2 - c, x.Left + x.Width / 2 - c, x.Top + x.Height / 2 + c);
            }
            using (Pen edge = new Pen(Theme.Border)) g.DrawRectangle(edge, 0, 0, W - 1, H - 1);
        }

        static Rectangle CloseBox { get { return new Rectangle(W - 44, 12, 30, 30); } }

        void PaintDone(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Smooth(g);
            Rectangle c = new Rectangle(Pad, HeaderH + 34, 38, 38);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(40, Theme.Ok))) g.FillEllipse(b, c);
            using (Pen p = new Pen(Theme.Ok, 2.6f))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                g.DrawLines(p, new[] { new Point(c.X + 11, c.Y + 20), new Point(c.X + 17, c.Y + 26), new Point(c.X + 28, c.Y + 13) });
            }
            using (Font f = Theme.Semi(13f))
                TextRenderer.DrawText(g, "You're all set", f, new Point(Pad + 52, HeaderH + 34), Theme.Text, TextFormatFlags.NoPadding);
        }

        void Drag(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (CloseBox.Contains(e.Location))
            {
                if (!busy) Close();
                return;
            }
            NativeDrag(Handle);
        }

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        static void NativeDrag(IntPtr h)
        {
            ReleaseCapture();
            SendMessage(h, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            foreach (Panel p in new[] { options, working, finished })
            {
                p.MouseMove += delegate (object s, MouseEventArgs m)
                {
                    bool h = CloseBox.Contains(m.Location);
                    if (h != closeHover) { closeHover = h; ((Control)s).Invalidate(CloseBox); }
                    ((Control)s).Cursor = h && !busy ? Cursors.Hand : Cursors.Default;
                };
                p.MouseLeave += delegate (object s, EventArgs m) { if (closeHover) { closeHover = false; ((Control)s).Invalidate(CloseBox); } };
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy) e.Cancel = true;
            base.OnFormClosing(e);
        }

        void Browse()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Choose where to install " + AppName + ". A \"" + AppName + "\" folder is made inside it.";
                d.SelectedPath = Directory.Exists(folder.Text) ? folder.Text : Path.GetDirectoryName(folder.Text);
                if (d.ShowDialog(this) == DialogResult.OK) folder.Text = Path.Combine(d.SelectedPath, AppName);
            }
        }

        void StartInstall()
        {
            string dir = folder.Text.Trim();
            bool sm = startMenu.Checked, dt = desktop.Checked;
            error.Text = "";
            busy = true;
            ShowPage(working);
            Thread t = new Thread(delegate ()
            {
                try
                {
                    Install(dir, sm, dt,
                        delegate (string s) { BeginInvoke((MethodInvoker)delegate { status.Text = s; }); },
                        delegate (int v) { BeginInvoke((MethodInvoker)delegate { bar.Value = v; percent.Text = v + "%"; }); });
                    BeginInvoke((MethodInvoker)delegate { Finished(Path.GetFullPath(dir)); });
                }
                catch (Exception ex)
                {
                    string msg = ex.Message;
                    BeginInvoke((MethodInvoker)delegate
                    {
                        busy = false;
                        error.Text = msg;
                        ShowPage(options);
                    });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        void Finished(string dir)
        {
            busy = false;
            installedDir = dir;
            doneText.Text = "Solar Tweaks Reborn is installed in " + dir + ".";
            if (launch.Checked)
            {
                Launch();
                Close();
                return;
            }
            ShowPage(finished);
        }

        void Launch()
        {
            if (installedDir == null) return;
            try
            {
                string exe = LauncherExe(installedDir);
                ProcessStartInfo p = new ProcessStartInfo(exe);
                p.WorkingDirectory = Path.GetDirectoryName(exe);
                Process.Start(p);
            }
            catch (Exception e)
            {
                MessageBox.Show(this, "Could not open the launcher: " + e.Message, AppName);
            }
        }
    }
}
