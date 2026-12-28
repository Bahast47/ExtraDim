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

// Per-display color ramp: gamma, plus warm tint and contrast when screens have separate
// settings. Windows keeps a ramp after the app ends, so the original is stored in the
// registry until it has been put back (even after a crash).
static class Gamma
{
    const string BaseKey = @"Software\ExtraDim\OriginalRamps";
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDC(string driver, string device, string port, IntPtr mode);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool GetDeviceGammaRamp(IntPtr dc, [Out] ushort[] ramp);
    [DllImport("gdi32.dll")] static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);

    // What each display was last given, so repeated calls with the same values cost nothing.
    static readonly Dictionary<string, string> applied = new Dictionary<string, string>();

    // Windows may have dropped the ramps (display change, resume): apply them again next time.
    public static void Forget() { applied.Clear(); }

    public static bool Set(string device, double gamma, double warm, double contrast, double dim)
    {
        bool plain = gamma == 1 && warm <= 0 && contrast == 1;
        // The dimming only matters as the contrast pivot; round it so a fade isn't a ramp per frame.
        string state = plain ? "" : gamma + "|" + warm + "|" + contrast + "|" + (contrast == 1 ? 0 : Math.Round(dim, 2));
        string last;
        if (applied.TryGetValue(device, out last) && last == state) return true;
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(BaseKey))
        {
            byte[] saved = k.GetValue(device) as byte[];
            if (plain && saved == null) { applied[device] = state; return true; } // never changed
            IntPtr dc = CreateDC(null, device, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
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
                    k.SetValue(device, saved);
                }
            }
            ok = ok && SetDeviceGammaRamp(dc, plain ? original : Curve(original, gamma, warm, contrast, dim));
            DeleteDC(dc);
            if (ok && plain) k.DeleteValue(device, false);
            if (ok) applied[device] = state;
            return ok;
        }
    }

    public static void RestoreAll()
    {
        Forget();
        foreach (Screen s in Screen.AllScreens) Set(s.DeviceName, 1, 0, 1, 0);
    }

    // Applies warmth, contrast and the gamma curve on top of the original ramp, keeping any
    // color calibration. Same math as Native.SetColors, so both ways look alike.
    static ushort[] Curve(ushort[] original, double gamma, double warm, double contrast, double dim)
    {
        double[] scale = { 1, 1 - 0.38 * warm, 1 - 0.75 * warm };
        double lift = 0.5 * (1 - dim) * (1 - contrast);
        ushort[] r = new ushort[768];
        for (int i = 0; i < 256; i++)
        {
            // Windows rejects a ramp that strays more than half the range from a straight line.
            int min = Math.Max(0, i - 128) << 8, max = (Math.Min(255, i + 128) << 8) | 0xFF;
            for (int ch = 0; ch < 3; ch++)
            {
                int c = ch * 256;
                double v = Math.Max(0, Math.Min(1, scale[ch] * (contrast * i / 255.0 + lift)));
                double pos = 255 * Math.Pow(v, 1 / gamma);
                int lo = Math.Min(254, (int)pos);
                double value = original[c + lo] + (original[c + lo + 1] - original[c + lo]) * (pos - lo);
                r[c + i] = (ushort)Math.Round(Math.Max(min, Math.Min(max, value)));
            }
        }
        return r;
    }
}

class ScreenSettings
{
    public int Dim, Warm, Contrast = 100, Gamma = 100;
    public bool Smart;
    public bool On = true; // off: the screen is left alone, but keeps its slider values
    public bool Linked;    // shares the values above with the other linked screens

    // What the screen actually gets.
    public int ActiveDim { get { return On ? Dim : 0; } }
    public int ActiveWarm { get { return On ? Warm : 0; } }
    public int ActiveContrast { get { return On ? Contrast : 100; } }
    public int ActiveGamma { get { return On ? Gamma : 100; } }

    // On and Linked stay the screen's own.
    public void CopyFrom(ScreenSettings o)
    {
        Dim = o.Dim;
        Warm = o.Warm;
        Contrast = o.Contrast;
        Gamma = o.Gamma;
        Smart = o.Smart;
    }
}

// Monitor model names ("DELL U2720Q") by display device ("\\.\DISPLAY1"), from Windows'
// display configuration. Empty for displays that don't report one.
static class Displays
{
    [StructLayout(LayoutKind.Sequential)] struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] struct PathInfo // DISPLAYCONFIG_PATH_INFO
    {
        public Luid SourceAdapter; public uint SourceId, SourceMode, SourceStatus;
        public Luid TargetAdapter; public uint TargetId, TargetMode, Technology, Rotation, Scaling, RefreshTop, RefreshBottom, ScanLines;
        public int Available; public uint TargetStatus, Flags;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SourceName // DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public uint Type, Size; public Luid Adapter; public uint Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct TargetName // DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public uint Type, Size; public Luid Adapter; public uint Id;
        public uint Flags, Technology; public ushort Maker, Product; public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Friendly;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] PathInfo[] paths, ref uint modeCount, IntPtr modes, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName info);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref TargetName info);

    public static Dictionary<string, string> Names()
    {
        Dictionary<string, string> names = new Dictionary<string, string>();
        try
        {
            uint pathCount, modeCount;
            if (GetDisplayConfigBufferSizes(2, out pathCount, out modeCount) != 0) return names; // 2: active displays only
            PathInfo[] paths = new PathInfo[pathCount];
            IntPtr modes = Marshal.AllocHGlobal((int)Math.Max(1, modeCount) * 64); // required, but not needed here
            int failed = QueryDisplayConfig(2, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            Marshal.FreeHGlobal(modes);
            if (failed != 0) return names;
            for (int i = 0; i < pathCount; i++)
            {
                SourceName source = new SourceName { Type = 1, Adapter = paths[i].SourceAdapter, Id = paths[i].SourceId };
                source.Size = (uint)Marshal.SizeOf(typeof(SourceName));
                TargetName target = new TargetName { Type = 2, Adapter = paths[i].TargetAdapter, Id = paths[i].TargetId };
                target.Size = (uint)Marshal.SizeOf(typeof(TargetName));
                if (DisplayConfigGetDeviceInfo(ref source) == 0 && DisplayConfigGetDeviceInfo(ref target) == 0
                    && !string.IsNullOrEmpty(target.Friendly))
                    names[source.Device] = target.Friendly;
            }
        }
        catch (EntryPointNotFoundException) { } // before Windows 7: screens are named by position only
        return names;
    }
}

// Black, click-through, always-on-top layer covering one monitor.
class Overlay : Form
{
    readonly Rectangle area;
    public double Factor = 1;  // share of its dimming setting this screen gets
    public double Target;
    public double Brightness = -1; // smoothed screen brightness, -1 until first measured
    public bool Excluded;     // hidden from capture, so smart dimming can't measure itself
    public Rectangle Area { get { return area; } }
    public readonly string Device;
    public readonly ScreenSettings S;
    public string Title;      // shown above its sliders
    public bool Primary;

    public Overlay(Rectangle bounds, string device, ScreenSettings settings)
    {
        area = bounds;
        Device = device;
        S = settings;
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

// The on/off button and sliders for one screen. These are created while the app runs,
// after the form's DPI scaling, so they size themselves.
class ScreenPanel : Panel
{
    public const int DesignWidth = 380, DesignHeight = 400;
    public readonly Overlay Screen;
    public bool ColorsOk = true, GammaOk = true;
    public bool Together; // all screens show the same, so the warm tint has its full range
    readonly float scale;
    readonly Label name = new Label();
    readonly Button power = new Button();
    readonly CheckBox link = new CheckBox();
    readonly ResetSlider dim = new ResetSlider();
    readonly ResetSlider warm = new ResetSlider();
    readonly ResetSlider contrast = new ResetSlider { Default = 100 };
    readonly ResetSlider gamma = new ResetSlider { Default = 100 };
    readonly CheckBox smart = new CheckBox();
    readonly Label dimLabel = new Label(), warmLabel = new Label(), contrastLabel = new Label(), gammaLabel = new Label();
    bool loading = true; // the controls are being filled in, not changed by the user

    public ScreenPanel(Overlay screen, bool canLink, float scale, MainForm owner)
    {
        Screen = screen;
        this.scale = scale;
        Size = new Size(Px(DesignWidth), Px(DesignHeight));

        name.Text = screen.Title;
        name.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        name.AutoEllipsis = true;
        Place(name, 16, 4, 266, 24);

        Place(power, 290, 0, 74, 28);
        power.Click += delegate { owner.Toggle(Screen); };

        link.Text = "Same settings as the other ticked screens";
        link.Visible = canLink;
        Place(link, 18, 32, 350, 26);
        link.CheckedChanged += delegate { if (!loading) owner.SetLinked(Screen, link.Checked); };

        Place(dimLabel, 16, 62, 348, 24);
        Place(dim, 10, 88, 360, 45);
        Range(dim, 0, MainForm.MaxDim, 0, MainForm.Step);
        dim.SmallChange = 1;
        dim.ValueChanged += delegate { if (!loading) owner.Edit(Screen, s => s.Dim = dim.Value, true); };

        smart.Text = "Smart dimming (keeps dark screens readable)";
        Place(smart, 18, 136, 350, 26);
        smart.CheckedChanged += delegate { if (!loading) owner.Edit(Screen, s => s.Smart = smart.Checked, true); };

        Place(warmLabel, 16, 174, 348, 24);
        Place(warm, 10, 200, 360, 45);
        Range(warm, 0, 100, 0, 10);
        warm.ValueChanged += delegate { if (!loading) owner.Edit(Screen, s => s.Warm = warm.Value, false); };

        Place(contrastLabel, 16, 250, 348, 24);
        Place(contrast, 10, 276, 360, 45);
        Range(contrast, 50, 150, 100, 10);
        contrast.ValueChanged += delegate { if (!loading) owner.Edit(Screen, s => s.Contrast = contrast.Value, false); };

        Place(gammaLabel, 16, 326, 348, 24);
        Place(gamma, 10, 352, 360, 45);
        Range(gamma, 50, 200, 100, 10);
        gamma.ValueChanged += delegate { if (!loading) owner.Edit(Screen, s => s.Gamma = gamma.Value, false); };

        BackColor = MainForm.DarkBack;
        foreach (Control c in Controls)
        {
            c.BackColor = MainForm.DarkBack;
            c.ForeColor = MainForm.DarkText;
        }
        power.FlatStyle = FlatStyle.Flat;
        power.FlatAppearance.BorderColor = Color.FromArgb(90, 90, 90);
    }

    // The form must not scale this panel a second time.
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { }
    protected override bool ScaleChildren { get { return false; } }

    int Px(int design) { return (int)Math.Round(design * scale); }

    void Place(Control c, int x, int y, int width, int height)
    {
        c.SetBounds(Px(x), Px(y), Px(width), Px(height));
        Controls.Add(c);
    }

    static void Range(ResetSlider s, int min, int max, int value, int jump)
    {
        s.Maximum = max;
        s.Value = value;
        s.Minimum = min;
        s.TickFrequency = 10;
        s.LargeChange = jump;
    }

    public void ShowSettings()
    {
        ScreenSettings s = Screen.S;
        loading = true;
        link.Checked = s.Linked;
        dim.Value = s.Dim;
        smart.Checked = s.Smart;
        warm.Value = s.Warm;
        contrast.Value = s.Contrast;
        gamma.Value = s.Gamma;
        loading = false;
        UpdateLabels();
    }

    public void UpdateLabels()
    {
        ScreenSettings s = Screen.S;
        power.Text = s.On ? "On" : "Off";
        power.BackColor = s.On ? Color.FromArgb(0, 99, 177) : Color.FromArgb(55, 55, 55);
        name.ForeColor = s.On ? MainForm.DarkText : MainForm.DarkMuted;

        string where = Together ? "PC" : "display";
        string text = s.Dim == 0 ? "off" : s.Dim + "%";
        if (s.Dim > 0 && !s.On) text += " (screen switched off)";
        else if (s.Dim > 0 && s.Smart)
            text = "up to " + s.Dim + "% (now " + Math.Round(Screen.Opacity / MainForm.Darkest * 100) + "%)";
        dimLabel.Text = "Extra dimming: " + text;
        contrastLabel.Text = ColorsOk ? "Contrast: " + s.Contrast + "%" : "Contrast: not available on this " + where;
        warmLabel.Text = !ColorsOk ? "Warm tint: not available on this " + where
            : s.Warm == 0 ? "Warm tint: off"
            : "Warm tint: " + s.Warm + "%" + (!Together && s.On && s.Warm > 65 ? " (stops near 65% unless all match)" : "");
        gammaLabel.Text = GammaOk ? "Gamma: " + (s.Gamma / 100.0).ToString("0.00")
            : "Gamma: not available on this display";
    }
}

class MainForm : Form
{
    public const int MaxDim = 100;
    public const double Darkest = 0.95; // how black 100% is: never fully black, so the screen always stays usable
    public const int Step = 5;
    const double SmartFloor = 0.7; // share of the dimming that even the darkest screens get
    const int PanelTop = 8, FormHeight = 590;
    public static readonly Color DarkBack = Color.FromArgb(32, 32, 32);
    public static readonly Color DarkText = Color.FromArgb(235, 235, 235);
    public static readonly Color DarkMuted = Color.FromArgb(150, 150, 150);
    const string SettingsKey = @"Software\ExtraDim";
    const string ScreensKey = @"Software\ExtraDim\Screens";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static readonly int ShowMessage = Native.RegisterWindowMessage("ExtraDim.Show");

    readonly List<Overlay> overlays = new List<Overlay>();
    // One per screen, in the same order as the overlays.
    readonly List<ScreenPanel> panels = new List<ScreenPanel>();
    // By display name; kept while a display is unplugged so it gets its settings back.
    readonly Dictionary<string, ScreenSettings> settings = new Dictionary<string, ScreenSettings>();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer topTimer = new System.Windows.Forms.Timer();
    readonly Bitmap sample = new Bitmap(48, 27);
    readonly System.Windows.Forms.Timer smartTimer = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer fadeTimer = new System.Windows.Forms.Timer();
    readonly float scale; // DPI scaling for what is laid out while running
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
        scale = CurrentAutoScaleDimensions.Width / 96f;
        ClientSize = new Size(ScreenPanel.DesignWidth, FormHeight);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        CheckBox startup = new CheckBox();
        startup.Text = "Start with Windows";
        startup.SetBounds(18, 414, 220, 26);
        startup.Checked = StartupEnabled();
        startup.CheckedChanged += delegate { SetStartup(startup.Checked); };

        Button reset = new Button();
        reset.Text = "Reset";
        reset.SetBounds(274, 412, 90, 30);
        reset.Click += delegate { ResetAll(); };

        Label help = new Label();
        help.ForeColor = DarkMuted;
        help.SetBounds(16, 452, 348, 132);
        help.Text = "Ctrl+Alt+Down: darker     Ctrl+Alt+Up: brighter\n"
                  + "Ctrl+Alt+End: reset everything\n"
                  + "The shortcuts dim the screen the mouse is on, and the screens sharing its settings.\n"
                  + "Double-click a slider to reset just that one.\nClosing this window keeps it in the tray.";
        Controls.AddRange(new Control[] { startup, reset, help });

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
        topTimer.Tick += delegate { foreach (Overlay o in overlays) if (o.S.ActiveDim > 0) o.BringToTop(); };
        topTimer.Start();

        smartTimer.Interval = 250;
        smartTimer.Tick += delegate { MeasureScreens(); };
        fadeTimer.Interval = 30;
        fadeTimer.Tick += delegate { Fade(); };

        BuildOverlays();
        ApplyDim();
    }

    // Dark title bar (Windows 10 20H1 and later; ignored elsewhere).
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        if (Native.DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0)
            Native.DwmSetWindowAttribute(Handle, 19, ref on, 4);
    }

    // The form's own DPI scaling may run after the panels were first laid out.
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitWindow();
    }

    int Px(int design) { return (int)Math.Round(design * scale); }

    void FitWindow()
    {
        ClientSize = new Size(Px(ScreenPanel.DesignWidth) * Math.Max(1, panels.Count), Px(FormHeight));
    }

    void BuildPanels()
    {
        foreach (ScreenPanel p in panels)
        {
            Controls.Remove(p);
            p.Dispose();
        }
        panels.Clear();
        for (int i = 0; i < overlays.Count; i++)
        {
            ScreenPanel p = new ScreenPanel(overlays[i], overlays.Count > 1, scale, this);
            p.Location = new Point(i * Px(ScreenPanel.DesignWidth), Px(PanelTop));
            panels.Add(p);
            Controls.Add(p);
            p.ShowSettings();
        }
        FitWindow();
    }

    // A slider or checkbox of one screen moved: linked screens follow.
    public void Edit(Overlay from, Action<ScreenSettings> change, bool dimming)
    {
        foreach (Overlay o in overlays)
            if (o == from || (from.S.Linked && o.S.Linked)) change(o.S);
        ShowSettings();
        if (dimming) ApplyDim();
        else ApplyColors();
    }

    // A screen that joins the linked ones takes over their settings.
    public void SetLinked(Overlay screen, bool linked)
    {
        screen.S.Linked = linked;
        if (linked)
            foreach (Overlay o in overlays)
                if (o != screen && o.S.Linked)
                {
                    screen.S.CopyFrom(o.S);
                    break;
                }
        ShowSettings();
        ApplyDim();
    }

    public void Toggle(Overlay screen)
    {
        screen.S.On = !screen.S.On;
        ShowSettings();
        ApplyDim();
    }

    void ShowSettings()
    {
        foreach (ScreenPanel p in panels) p.ShowSettings();
    }

    void ResetAll()
    {
        foreach (Overlay o in overlays)
        {
            o.S.Dim = 0;
            o.S.Warm = 0;
            o.S.Contrast = 100;
            o.S.Gamma = 100;
            o.S.On = true;
        }
        ShowSettings();
        ApplyDim();
    }

    // Shortcut pressed: dims the screen the mouse is on, and the screens linked to it.
    void Nudge(int by)
    {
        Overlay at = null;
        Point mouse = Cursor.Position;
        foreach (Overlay o in overlays) if (o.Primary) at = o; // in case the mouse is on none of them
        foreach (Overlay o in overlays) if (o.Area.Contains(mouse)) at = o;
        foreach (Overlay o in overlays)
            if (o == at || (at != null && at.S.Linked && o.S.Linked)) o.S.Dim = Math.Max(0, Math.Min(MaxDim, o.S.Dim + by));
        ShowSettings();
        ApplyDim();
    }

    // When every screen shows the same, one desktop-wide color effect does warmth and
    // contrast, with the full warm range. Otherwise each screen gets them through its own
    // color ramp instead.
    void ApplyColors()
    {
        bool together = true;
        if (overlays.Count > 1)
            foreach (Overlay o in overlays) together &= o.S.Linked && o.S.On;
        if (together)
        {
            bool colors = true, ramps = true;
            if (overlays.Count > 0)
            {
                ScreenSettings s = overlays[0].S;
                double dim = 0; // the darkest screen decides, so none of them gets crushed to black
                foreach (Overlay o in overlays) dim = Math.Max(dim, o.Opacity);
                colors = Native.SetColors(s.ActiveWarm / 100.0, s.ActiveContrast / 100.0, dim);
                foreach (Overlay o in overlays) ramps &= Gamma.Set(o.Device, s.ActiveGamma / 100.0, 0, 1, 0);
            }
            foreach (ScreenPanel p in panels)
            {
                p.ColorsOk = colors;
                p.GammaOk = ramps;
            }
        }
        else
        {
            Native.SetColors(0, 1, 0);
            for (int i = 0; i < overlays.Count; i++)
            {
                ScreenSettings s = overlays[i].S;
                bool ok = Gamma.Set(overlays[i].Device, s.ActiveGamma / 100.0, s.ActiveWarm / 100.0, s.ActiveContrast / 100.0, overlays[i].Opacity);
                if (i < panels.Count) panels[i].ColorsOk = panels[i].GammaOk = ok;
            }
        }
        foreach (ScreenPanel p in panels)
        {
            p.Together = together;
            p.UpdateLabels();
        }

        string tip = "";
        foreach (Overlay o in overlays)
        {
            tip += (tip == "" ? "" : " / ") + (o.S.ActiveDim == 0 ? "off" : o.S.ActiveDim + "%");
            if (together) break; // all the same
        }
        tip = "ExtraDim - " + (tip == "" ? "off" : tip);
        tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip; // Windows' limit
    }

    // Dark screens get SmartFloor of the slider's dimming, bright ones all of it.
    void MeasureScreens()
    {
        foreach (Overlay o in overlays)
        {
            if (!o.Excluded || !o.S.Smart || o.S.ActiveDim == 0) continue;
            double b = Native.SampleBrightness(o.Area, sample);
            if (b < 0) continue;
            // Average brightness over the last ~5 seconds so brief flashes (menus, scrolling,
            // video cuts) don't make the dimming jump around.
            o.Brightness = o.Brightness < 0 ? b : o.Brightness + (b - o.Brightness) * 0.05;
            // Full dimming already from moderately bright screens.
            double f = SmartFloor + (1 - SmartFloor) * Math.Max(0, Math.Min(1, (o.Brightness - 0.08) / 0.37));
            // Ignore small changes so the screen doesn't shimmer, but still settle at the ends.
            if (Math.Abs(f - o.Factor) > 0.10 || f == 1 || f == SmartFloor) o.Factor = f;
            o.Target = o.S.ActiveDim / 100.0 * Darkest * o.Factor;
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
        BeginInvoke((MethodInvoker)delegate { BuildOverlays(); Gamma.Forget(); ApplyDim(); });
    }

    void OnPowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) BeginInvoke((MethodInvoker)delegate { Gamma.Forget(); ApplyColors(); });
    }

    // One overlay per monitor, left to right, and the sliders that go with them.
    void BuildOverlays()
    {
        foreach (Overlay o in overlays) o.Dispose();
        overlays.Clear();

        Screen[] screens = (Screen[])Screen.AllScreens.Clone();
        Array.Sort(screens, (a, b) => a.Bounds.X != b.Bounds.X ? a.Bounds.X.CompareTo(b.Bounds.X) : a.Bounds.Y.CompareTo(b.Bounds.Y));
        Rectangle main = Screen.PrimaryScreen.Bounds;
        Dictionary<string, string> models = Displays.Names();
        foreach (Screen s in screens)
        {
            ScreenSettings st;
            if (!settings.TryGetValue(s.DeviceName, out st))
            {
                st = LoadScreen(s.DeviceName);
                if (st.Linked) // a screen plugged in later joins the linked ones
                    foreach (ScreenSettings known in settings.Values)
                        if (known.Linked)
                        {
                            st.CopyFrom(known);
                            break;
                        }
                settings[s.DeviceName] = st;
            }

            // "DELL U2720Q (left)", or "Left screen" when the monitor doesn't report a name.
            Rectangle r = s.Bounds;
            string where = s.Primary ? "main" : r.Right <= main.Left ? "left" : r.Left >= main.Right ? "right"
                : r.Bottom <= main.Top ? "upper" : "lower";
            string model;
            string title = models.TryGetValue(s.DeviceName, out model) ? model + " (" + where + ")"
                : char.ToUpper(where[0]) + where.Substring(1) + " screen";
            int same = 1;
            foreach (Overlay o in overlays) if (o.Title == title || o.Title.StartsWith(title + " ")) same++;
            if (same > 1) title += " " + same;

            Overlay added = new Overlay(s.Bounds, s.DeviceName, st);
            added.Title = title;
            added.Primary = s.Primary;
            overlays.Add(added);
        }
        BuildPanels();
    }

    void ApplyDim()
    {
        fadeTimer.Stop();
        bool measuring = false;
        foreach (Overlay o in overlays)
        {
            int dim = o.S.ActiveDim;
            if (!o.S.Smart) o.Factor = 1;
            else if (dim > 0) measuring = true;
            o.Target = dim / 100.0 * Darkest * o.Factor;
            o.Opacity = o.Target;
            if (dim == 0) o.Hide();
            else
            {
                if (!o.Visible) o.Show();
                o.BringToTop();
            }
        }
        smartTimer.Enabled = measuring;
        ApplyColors();
    }

    static int LoadSetting(string key, string name, int fallback, int max)
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
        {
            object v = k == null ? null : k.GetValue(name);
            return v is int ? Math.Max(0, Math.Min(max, (int)v)) : fallback;
        }
    }

    // A screen seen for the first time starts from the main screen's last settings.
    static ScreenSettings LoadScreen(string device)
    {
        ScreenSettings s = new ScreenSettings();
        string p = device + ":";
        s.Dim = LoadSetting(ScreensKey, p + "Dim", LoadSetting(SettingsKey, "Dim", 0, MaxDim), MaxDim);
        s.Smart = LoadSetting(ScreensKey, p + "Smart", LoadSetting(SettingsKey, "Smart", 0, 1), 1) == 1;
        s.Warm = LoadSetting(ScreensKey, p + "Warm", LoadSetting(SettingsKey, "Warm", 0, 100), 100);
        s.Contrast = Math.Max(50, LoadSetting(ScreensKey, p + "Contrast", LoadSetting(SettingsKey, "Contrast", 100, 150), 150));
        s.Gamma = Math.Max(50, LoadSetting(ScreensKey, p + "Gamma", LoadSetting(SettingsKey, "Gamma", 100, 200), 200));
        s.Linked = LoadSetting(ScreensKey, p + "Linked", LoadSetting(SettingsKey, "Linked", 1, 1), 1) == 1;
        s.On = LoadSetting(ScreensKey, p + "On", 1, 1) == 1;
        return s;
    }

    static void SaveScreen(RegistryKey k, string prefix, ScreenSettings s)
    {
        k.SetValue(prefix + "Dim", s.Dim);
        k.SetValue(prefix + "Smart", s.Smart ? 1 : 0);
        k.SetValue(prefix + "Warm", s.Warm);
        k.SetValue(prefix + "Contrast", s.Contrast);
        k.SetValue(prefix + "Gamma", s.Gamma);
        k.SetValue(prefix + "Linked", s.Linked ? 1 : 0);
        k.SetValue(prefix + "On", s.On ? 1 : 0);
    }

    void SaveSettings()
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
        {
            foreach (Overlay o in overlays) if (o.Primary) SaveScreen(k, "", o.S);
        }
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(ScreensKey))
            foreach (KeyValuePair<string, ScreenSettings> p in settings) SaveScreen(k, p.Key + ":", p.Value);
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
            if (id == 1) Nudge(Step);
            else if (id == 2) Nudge(-Step);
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
        Gamma.RestoreAll();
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
