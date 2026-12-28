using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Native
{
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h,
        IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("Magnification.dll")] static extern bool MagInitialize();
    [DllImport("Magnification.dll")] static extern bool MagUninitialize();
    [DllImport("Magnification.dll")] static extern bool MagSetFullscreenColorEffect(float[] matrix);

    static bool magReady;

    // Warmth scales green and blue down, which keeps blacks black.
    // Contrast pivots on the middle of the dimmed range: Windows applies this after the
    // dark overlay, so pivoting on mid-gray would turn a heavily dimmed screen black.
    public static bool SetColors(double amount, double contrast, double dim)
    {
        if (!magReady)
        {
            if (amount <= 0 && contrast == 1) return true;
            magReady = MagInitialize();
            if (!magReady) return false;
        }
        float g = (float)(1 - 0.38 * amount), b = (float)(1 - 0.75 * amount);
        float c = (float)contrast, t = (float)(0.5 * (1 - dim) * (1 - contrast));
        return MagSetFullscreenColorEffect(new float[] {
            c, 0, 0, 0, 0,
            0, c * g, 0, 0, 0,
            0, 0, c * b, 0, 0,
            0, 0, 0, 1, 0,
            t, t * g, t * b, 0, 1 });
    }

    public static void EndColors()
    {
        if (!magReady) return;
        SetColors(0, 1, 0);
        MagUninitialize();
        magReady = false;
    }

    // Average brightness (0-1) of a screen area from a tiny in-memory sample, or -1 if unreadable.
    public static double SampleBrightness(Rectangle area, Bitmap sample)
    {
        bool ok;
        using (Graphics g = Graphics.FromImage(sample))
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr dst = g.GetHdc();
            SetStretchBltMode(dst, 3); // COLORONCOLOR: cheapest
            ok = StretchBlt(dst, 0, 0, sample.Width, sample.Height,
                screen, area.X, area.Y, area.Width, area.Height, 0xCC0020);
            g.ReleaseHdc(dst);
            ReleaseDC(IntPtr.Zero, screen);
        }
        if (!ok) return -1;
        double sum = 0;
        for (int y = 0; y < sample.Height; y++)
            for (int x = 0; x < sample.Width; x++)
            {
                Color c = sample.GetPixel(x, y);
                sum += 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
            }
        return sum / (255.0 * sample.Width * sample.Height);
    }
}

// Gamma via each display's color ramp. Windows keeps a ramp after the app ends, so the
// original is stored in the registry until it has been put back (even after a crash).
static class Gamma
{
    const string BaseKey = @"Software\ExtraDim\OriginalRamps";
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDC(string driver, string device, string port, IntPtr mode);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool GetDeviceGammaRamp(IntPtr dc, [Out] ushort[] ramp);
    [DllImport("gdi32.dll")] static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);

    public static bool Set(double gamma)
    {
        bool all = true;
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(BaseKey))
            foreach (Screen s in Screen.AllScreens)
            {
                byte[] saved = k.GetValue(s.DeviceName) as byte[];
                if (gamma == 1 && saved == null) continue; // never changed
                IntPtr dc = CreateDC(null, s.DeviceName, null, IntPtr.Zero);
                if (dc == IntPtr.Zero) { all = false; continue; }
                ushort[] original = new ushort[768];
                bool ok = true;
                if (saved != null && saved.Length == 1536) Buffer.BlockCopy(saved, 0, original, 0, 1536);
                else
                {
                    ok = GetDeviceGammaRamp(dc, original);
                    if (ok)
                    {
                        saved = new byte[1536];
                        Buffer.BlockCopy(original, 0, saved, 0, 1536);
                        k.SetValue(s.DeviceName, saved);
                    }
                }
                ok = ok && SetDeviceGammaRamp(dc, gamma == 1 ? original : Curve(original, gamma));
                DeleteDC(dc);
                if (ok && gamma == 1) k.DeleteValue(s.DeviceName, false);
                all &= ok;
            }
        return all;
    }

    // Applies the gamma curve on top of the original ramp, keeping any color calibration.
    static ushort[] Curve(ushort[] original, double gamma)
    {
        ushort[] r = new ushort[768];
        for (int i = 0; i < 256; i++)
        {
            double pos = 255 * Math.Pow(i / 255.0, 1 / gamma);
            int lo = Math.Min(254, (int)pos);
            for (int c = 0; c < 768; c += 256)
                r[c + i] = (ushort)Math.Round(original[c + lo] + (original[c + lo + 1] - original[c + lo]) * (pos - lo));
        }
        return r;
    }
}

// Black, click-through, always-on-top layer covering one monitor.
class Overlay : Form
{
    readonly Rectangle area;
    public double Factor = 1;  // share of the slider's dimming this screen gets
    public double Target;
    public double Brightness = -1; // smoothed screen brightness, -1 until first measured
    public bool Excluded;     // hidden from capture, so smart dimming can't measure itself
    public Rectangle Area { get { return area; } }

    public Overlay(Rectangle bounds)
    {
        area = bounds;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Opacity = 0;
        Bounds = bounds;
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams p = base.CreateParams;
            // TOPMOST | TRANSPARENT (click-through) | TOOLWINDOW | LAYERED | NOACTIVATE
            p.ExStyle |= 0x8 | 0x20 | 0x80 | 0x80000 | 0x8000000;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Excluded = Native.SetWindowDisplayAffinity(Handle, 0x11); // keep screenshots at normal brightness
    }

    public void BringToTop()
    {
        // TOPMOST, NOACTIVATE
        Native.SetWindowPos(Handle, new IntPtr(-1), area.X, area.Y, area.Width, area.Height, 0x10);
    }
}

class DarkMenuColors : ProfessionalColorTable
{
    static readonly Color Back = Color.FromArgb(43, 43, 43);
    static readonly Color Hover = Color.FromArgb(65, 65, 65);
    public override Color ToolStripDropDownBackground { get { return Back; } }
    public override Color ImageMarginGradientBegin { get { return Back; } }
    public override Color ImageMarginGradientMiddle { get { return Back; } }
    public override Color ImageMarginGradientEnd { get { return Back; } }
    public override Color MenuBorder { get { return Color.FromArgb(70, 70, 70); } }
    public override Color MenuItemBorder { get { return Hover; } }
    public override Color MenuItemSelected { get { return Hover; } }
    public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
    public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
}

// Slider that returns to its default on double-click. Windows sliders don't reliably
// report double-clicks, so two quick presses in the same spot are detected here.
class ResetSlider : TrackBar
{
    public int Default;
    int lastTime;
    Point lastPos;
    bool armed;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x201 || m.Msg == 0x203) // WM_LBUTTONDOWN, WM_LBUTTONDBLCLK
        {
            long l = m.LParam.ToInt64();
            Point pos = new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
            int now = Environment.TickCount;
            Size near = SystemInformation.DoubleClickSize;
            bool twice = m.Msg == 0x203 || (armed
                && unchecked(now - lastTime) <= SystemInformation.DoubleClickTime
                && Math.Abs(pos.X - lastPos.X) <= near.Width
                && Math.Abs(pos.Y - lastPos.Y) <= near.Height);
            armed = !twice;
            lastTime = now;
            lastPos = pos;
            if (twice)
            {
                Value = Default;
                return; // don't let this press move the slider again
            }
        }
        base.WndProc(ref m);
    }
}

class MainForm : Form
{
    const int MaxDim = 90; // never fully black, so the screen always stays usable
    const int Step = 5;
    const double SmartFloor = 0.7; // share of the dimming that even the darkest screens get
    static readonly Color DarkBack = Color.FromArgb(32, 32, 32);
    static readonly Color DarkText = Color.FromArgb(235, 235, 235);
    static readonly Color DarkMuted = Color.FromArgb(150, 150, 150);
    const string SettingsKey = @"Software\ExtraDim";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static readonly int ShowMessage = Native.RegisterWindowMessage("ExtraDim.Show");

    readonly List<Overlay> overlays = new List<Overlay>();
    readonly ResetSlider slider = new ResetSlider();
    readonly Label label = new Label();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer topTimer = new System.Windows.Forms.Timer();
    readonly ResetSlider warm = new ResetSlider();
    readonly Label warmLabel = new Label();
    readonly ResetSlider contrast = new ResetSlider { Default = 100 };
    readonly Label contrastLabel = new Label();
    readonly ResetSlider gamma = new ResetSlider { Default = 100 };
    readonly Label gammaLabel = new Label();
    readonly CheckBox smart = new CheckBox();
    readonly Bitmap sample = new Bitmap(48, 27);
    readonly System.Windows.Forms.Timer smartTimer = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer fadeTimer = new System.Windows.Forms.Timer();
    bool allowShow;
    bool exiting;

    public MainForm(bool startHidden)
    {
        allowShow = !startHidden;
        Text = "ExtraDim";
        Icon = MakeIcon();
        Font = new Font("Segoe UI", 10f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(380, 482);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        label.SetBounds(16, 14, 348, 24);
        slider.SetBounds(10, 42, 360, 45);
        slider.Maximum = MaxDim;
        slider.TickFrequency = 10;
        slider.SmallChange = 1;
        slider.LargeChange = Step;
        slider.ValueChanged += delegate { ApplyDim(); };

        smart.Text = "Smart dimming (keeps dark screens readable)";
        smart.SetBounds(18, 90, 350, 26);
        smart.CheckedChanged += delegate { ApplyDim(); };

        warmLabel.SetBounds(16, 128, 348, 24);
        warm.SetBounds(10, 154, 360, 45);
        warm.Maximum = 100;
        warm.TickFrequency = 10;
        warm.LargeChange = 10;
        warm.ValueChanged += delegate { ApplyColors(); };

        contrastLabel.SetBounds(16, 204, 348, 24);
        contrast.SetBounds(10, 230, 360, 45);
        contrast.Maximum = 150;
        contrast.Value = 100;
        contrast.Minimum = 50;
        contrast.TickFrequency = 10;
        contrast.LargeChange = 10;
        contrast.ValueChanged += delegate { ApplyColors(); };

        gammaLabel.SetBounds(16, 280, 348, 24);
        gamma.SetBounds(10, 306, 360, 45);
        gamma.Maximum = 200;
        gamma.Value = 100;
        gamma.Minimum = 50;
        gamma.TickFrequency = 10;
        gamma.LargeChange = 10;
        gamma.ValueChanged += delegate { ApplyGamma(); };

        CheckBox startup = new CheckBox();
        startup.Text = "Start with Windows";
        startup.SetBounds(18, 356, 220, 26);
        startup.Checked = StartupEnabled();
        startup.CheckedChanged += delegate { SetStartup(startup.Checked); };

        Button reset = new Button();
        reset.Text = "Reset";
        reset.SetBounds(274, 354, 90, 30);
        reset.Click += delegate { ResetAll(); };

        Label help = new Label();
        help.ForeColor = DarkMuted;
        help.SetBounds(16, 394, 348, 82);
        help.Text = "Ctrl+Alt+Down: darker     Ctrl+Alt+Up: brighter\n"
                  + "Ctrl+Alt+End: reset everything\nDouble-click a slider to reset just that one.\nClosing this window keeps it in the tray.";
        Controls.AddRange(new Control[] { label, slider, smart, warmLabel, warm, contrastLabel, contrast, gammaLabel, gamma, startup, reset, help });

        // Dark mode
        BackColor = DarkBack;
        ForeColor = DarkText;
        foreach (Control c in Controls)
        {
            c.BackColor = DarkBack;
            if (c != help) c.ForeColor = DarkText;
        }
        reset.FlatStyle = FlatStyle.Flat;
        reset.BackColor = Color.FromArgb(55, 55, 55);
        reset.FlatAppearance.BorderColor = Color.FromArgb(90, 90, 90);
        reset.FlatAppearance.MouseOverBackColor = Color.FromArgb(70, 70, 70);
        reset.FlatAppearance.MouseDownBackColor = Color.FromArgb(85, 85, 85);

        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, delegate { Reveal(); });
        menu.Items.Add("Reset", null, delegate { ResetAll(); });
        menu.Items.Add("Exit", null, delegate { exiting = true; Close(); Application.Exit(); });
        tray.Icon = Icon;
        menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
        menu.ForeColor = DarkText;
        tray.ContextMenuStrip = menu;
        tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Reveal(); };
        tray.Visible = true;

        IntPtr h = Handle; // create now so hotkeys work while hidden
        bool ok = Native.RegisterHotKey(h, 1, 3, (uint)Keys.Down);
        ok &= Native.RegisterHotKey(h, 2, 3, (uint)Keys.Up);
        ok &= Native.RegisterHotKey(h, 3, 3 | 0x4000, (uint)Keys.End);
        if (!ok) help.Text = "Some Ctrl+Alt+Down/Up/End shortcuts are already used\nby another app. The slider still works.";

        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.PowerModeChanged += OnPowerChanged;
        topTimer.Interval = 1000;
        topTimer.Tick += delegate { if (slider.Value > 0) foreach (Overlay o in overlays) o.BringToTop(); };
        topTimer.Start();

        smartTimer.Interval = 250;
        smartTimer.Tick += delegate { MeasureScreens(); };
        fadeTimer.Interval = 30;
        fadeTimer.Tick += delegate { Fade(); };

        BuildOverlays();
        slider.Value = LoadSetting("Dim", 0, MaxDim);
        smart.Checked = LoadSetting("Smart", 0, 1) == 1;
        warm.Value = LoadSetting("Warm", 0, 100);
        contrast.Value = Math.Max(50, LoadSetting("Contrast", 100, 150));
        gamma.Value = Math.Max(50, LoadSetting("Gamma", 100, 200));
        ApplyDim();
        ApplyGamma();
    }

    // Dark title bar (Windows 10 20H1 and later; ignored elsewhere).
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        if (Native.DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0)
            Native.DwmSetWindowAttribute(Handle, 19, ref on, 4);
    }

    void ResetAll()
    {
        slider.Value = 0;
        warm.Value = 0;
        contrast.Value = 100;
        gamma.Value = 100;
    }

    void ApplyGamma()
    {
        bool ok = Gamma.Set(gamma.Value / 100.0);
        gammaLabel.Text = ok ? "Gamma: " + (gamma.Value / 100.0).ToString("0.00")
            : "Gamma: not available on this display";
    }

    void ApplyColors()
    {
        double dim = 0; // the darkest screen decides, so none of them gets crushed to black
        foreach (Overlay o in overlays) dim = Math.Max(dim, o.Opacity);
        bool ok = Native.SetColors(warm.Value / 100.0, contrast.Value / 100.0, dim);
        contrastLabel.Text = ok ? "Contrast: " + contrast.Value + "%" : "Contrast: not available on this PC";
        warmLabel.Text = !ok ? "Warm tint: not available on this PC"
            : warm.Value == 0 ? "Warm tint: off" : "Warm tint: " + warm.Value + "%";
    }

    // Dark screens get SmartFloor of the slider's dimming, bright ones all of it.
    void MeasureScreens()
    {
        foreach (Overlay o in overlays)
        {
            if (!o.Excluded) continue;
            double b = Native.SampleBrightness(o.Area, sample);
            if (b < 0) continue;
            // Average brightness over the last ~5 seconds so brief flashes (menus, scrolling,
            // video cuts) don't make the dimming jump around.
            o.Brightness = o.Brightness < 0 ? b : o.Brightness + (b - o.Brightness) * 0.05;
            // Full dimming already from moderately bright screens.
            double f = SmartFloor + (1 - SmartFloor) * Math.Max(0, Math.Min(1, (o.Brightness - 0.08) / 0.37));
            // Ignore small changes so the screen doesn't shimmer, but still settle at the ends.
            if (Math.Abs(f - o.Factor) > 0.10 || f == 1 || f == SmartFloor) o.Factor = f;
            o.Target = slider.Value / 100.0 * o.Factor;
            if (o.Target != o.Opacity) fadeTimer.Start();
        }
    }

    void Fade()
    {
        bool moving = false;
        foreach (Overlay o in overlays)
        {
            double gap = o.Target - o.Opacity;
            if (Math.Abs(gap) < 0.004) o.Opacity = o.Target;
            else
            {
                // Ease toward the target, capped so a full swing takes about 5 seconds.
                double step = gap * (gap > 0 ? 0.03 : 0.02); // darken a bit faster than brighten
                double max = gap > 0 ? 0.005 : 0.004, min = 0.001;
                step = Math.Sign(step) * Math.Max(min, Math.Min(max, Math.Abs(step)));
                if (Math.Abs(step) > Math.Abs(gap)) step = gap;
                o.Opacity += step;
                moving = true;
            }
        }
        if (!moving) fadeTimer.Stop();
        ApplyColors();
        UpdateLabel();
    }

    void UpdateLabel()
    {
        int dim = slider.Value;
        string text = dim == 0 ? "off" : dim + "%";
        if (dim > 0 && smart.Checked && overlays.Count > 0)
            text = "up to " + dim + "% (now " + Math.Round(overlays[0].Opacity * 100) + "%)";
        label.Text = "Extra dimming: " + text;
        tray.Text = "ExtraDim - " + (dim == 0 ? "off" : dim + "%");
    }

    static Icon MakeIcon()
    {
        using (Bitmap b = new Bitmap(32, 32))
        using (Graphics g = Graphics.FromImage(b))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.DimGray, 1, 1, 30, 30);
            g.FillPie(Brushes.Gold, 3, 3, 26, 26, 90, 180);
            return Icon.FromHandle(b.GetHicon());
        }
    }

    void OnDisplayChanged(object sender, EventArgs e)
    {
        BeginInvoke((MethodInvoker)delegate { BuildOverlays(); ApplyDim(); ApplyGamma(); });
    }

    void OnPowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) BeginInvoke((MethodInvoker)delegate { ApplyGamma(); });
    }

    void BuildOverlays()
    {
        foreach (Overlay o in overlays) o.Dispose();
        overlays.Clear();
        foreach (Screen s in Screen.AllScreens) overlays.Add(new Overlay(s.Bounds));
    }

    void ApplyDim()
    {
        int dim = slider.Value;
        fadeTimer.Stop();
        smartTimer.Enabled = smart.Checked && dim > 0;
        foreach (Overlay o in overlays)
        {
            if (!smart.Checked) o.Factor = 1;
            o.Target = dim / 100.0 * o.Factor;
            o.Opacity = o.Target;
            if (dim == 0) o.Hide();
            else
            {
                if (!o.Visible) o.Show();
                o.BringToTop();
            }
        }
        ApplyColors();
        UpdateLabel();
    }

    static int LoadSetting(string name, int fallback, int max)
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey))
        {
            object v = k == null ? null : k.GetValue(name);
            return v is int ? Math.Max(0, Math.Min(max, (int)v)) : fallback;
        }
    }

    void SaveSettings()
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
        {
            k.SetValue("Dim", slider.Value);
            k.SetValue("Smart", smart.Checked ? 1 : 0);
            k.SetValue("Warm", warm.Value);
            k.SetValue("Contrast", contrast.Value);
            k.SetValue("Gamma", gamma.Value);
        }
    }

    static bool StartupEnabled()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k != null && k.GetValue("ExtraDim") != null;
    }

    static void SetStartup(bool on)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) k.SetValue("ExtraDim", "\"" + Application.ExecutablePath + "\" --hidden");
            else k.DeleteValue("ExtraDim", false);
        }
    }

    void Reveal()
    {
        allowShow = true;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void SetVisibleCore(bool value)
    {
        base.SetVisibleCore(value && allowShow);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x312) // WM_HOTKEY
        {
            int id = m.WParam.ToInt32();
            if (id == 1) slider.Value = Math.Min(MaxDim, slider.Value + Step);
            else if (id == 2) slider.Value = Math.Max(0, slider.Value - Step);
            else if (id == 3) ResetAll();
        }
        else if (m.Msg == ShowMessage) Reveal();
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveSettings();
        if (!exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    public void Cleanup()
    {
        SaveSettings();
        topTimer.Stop();
        smartTimer.Stop();
        fadeTimer.Stop();
        Gamma.Set(1);
        Native.EndColors();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.PowerModeChanged -= OnPowerChanged;
        tray.Visible = false;
        tray.Dispose();
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        bool first;
        using (Mutex mutex = new Mutex(true, "ExtraDim.SingleInstance", out first))
        {
            if (!first)
            {
                // Already running: ask that copy to show its window.
                Native.PostMessage(new IntPtr(0xFFFF), MainForm.ShowMessage, IntPtr.Zero, IntPtr.Zero);
                return;
            }
            Native.SetProcessDpiAwarenessContext(new IntPtr(-2)); // system DPI aware
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            MainForm form = new MainForm(Array.IndexOf(args, "--hidden") >= 0);
            Application.ApplicationExit += delegate { form.Cleanup(); };
            Application.Run(form);
        }
    }
}
