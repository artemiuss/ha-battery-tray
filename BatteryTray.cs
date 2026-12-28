// Inverter Battery Tray: a Windows tray icon for the Home Assistant inverter.
// Background: green = grid on, red = grid off (running on battery), grey = no data.
// Foreground: battery SOC %. Hover for details, left-click opens the Electricity dashboard.
//
// Build:  build.cmd   (uses the .NET Framework 4 compiler that ships with Windows)
// Setup: right-click -> Settings. See README for legacy configuration.
// Test:   BatteryTray.exe --render on 69 out.png [size]   (draws the icon to a PNG and exits)

using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Inverter Battery Tray")]
[assembly: AssemblyProduct("Inverter Battery Tray")]
[assembly: AssemblyVersion("0.6.0.0")]
[assembly: AssemblyFileVersion("0.6.0.0")]

static class Native
{
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr handle);
    public const int SM_CXSMICON = 49;
}

static class IconPainter
{
    public static readonly Color Green = Color.FromArgb(22, 163, 74);
    public static readonly Color Red = Color.FromArgb(220, 38, 38);
    public static readonly Color Grey = Color.FromArgb(107, 114, 128);

    public static Bitmap Draw(Color background, string text, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            float r = size * 0.22f;
            using (var box = RoundedRect(new RectangleF(0, 0, size, size), r))
            using (var brush = new SolidBrush(background))
                g.FillPath(brush, box);

            using (var family = new FontFamily("Segoe UI"))
            using (var glyphs = new GraphicsPath())
            {
                glyphs.AddString(text, family, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
                RectangleF b = glyphs.GetBounds();
                if (b.Width > 0 && b.Height > 0)
                {
                    // Fit the digits: up to 60% of the icon height, full width minus a small margin.
                    // Three digits ("100") may be squeezed horizontally, but not below 75% aspect.
                    float maxW = size - Math.Max(2f, size * 0.08f) * 2;
                    float maxH = size * 0.60f;
                    float sy = maxH / b.Height;
                    float sx = Math.Min(sy, maxW / b.Width);
                    if (sx < sy * 0.75f) sy = sx / 0.75f;
                    using (var m = new Matrix())
                    {
                        m.Translate(size / 2f, size / 2f);
                        m.Scale(sx, sy);
                        m.Translate(-(b.X + b.Width / 2f), -(b.Y + b.Height / 2f));
                        glyphs.Transform(m);
                    }
                    g.FillPath(Brushes.White, glyphs);
                }
            }
        }
        return bmp;
    }

    static GraphicsPath RoundedRect(RectangleF rc, float r)
    {
        var p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(rc.X, rc.Y, d, d, 180, 90);
        p.AddArc(rc.Right - d, rc.Y, d, d, 270, 90);
        p.AddArc(rc.Right - d, rc.Bottom - d, d, d, 0, 90);
        p.AddArc(rc.X, rc.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

// Track only usable samples. A fresh profile starts quietly, including during an outage.
sealed class PowerAlerts
{
    public bool Grid = true;
    public int Threshold = 20;
    string previous;
    bool low;

    public static readonly int[] Choices = { 0, 10, 15, 20, 25, 30, 40, 50 };

    public static PowerAlerts Load(string folder)
    {
        try
        {
            string[] parts = File.ReadAllLines(Path.Combine(folder, "alerts.txt"));
            int value;
            if (parts.Length == 2 && (parts[0] == "on" || parts[0] == "off") &&
                Int32.TryParse(parts[1], out value) && Array.IndexOf(Choices, value) >= 0)
                return new PowerAlerts { Grid = parts[0] == "on", Threshold = value };
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new PowerAlerts();
    }

    public void Save(string folder, bool grid, int threshold)
    {
        if (Array.IndexOf(Choices, threshold) < 0) throw new ArgumentOutOfRangeException("threshold");
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, "alerts.txt"), new string[] {
            grid ? "on" : "off", threshold.ToString(CultureInfo.InvariantCulture)
        });
        Grid = grid;
        if (Threshold != threshold) Reset();
        Threshold = threshold;
    }

    public void Reset()
    {
        previous = null;
        low = false;
    }

    public string Observe(string grid, double charge)
    {
        if ((grid != "on" && grid != "off") || Double.IsNaN(charge) || charge < 0 || charge > 100)
            return "";
        bool below = Threshold > 0 && charge <= Threshold;
        bool outage = previous == "on" && grid == "off";
        bool restored = previous == "off" && grid == "on";
        bool warn = previous != null && below && (!low || outage);
        if (below) low = true;
        else if (charge >= Threshold + 5) low = false;
        previous = grid;

        string message = Grid && outage ? "Grid power lost." : Grid && restored ? "Grid power restored." : "";
        if (warn) message += (message == "" ? "" : " ") + "Low battery.";
        if (message == "") return "";
        return message + " Charge " + charge.ToString("0.#", CultureInfo.CurrentCulture) + "%.";
    }
}

class TrayApp : ApplicationContext
{
    const int PollMs = 10000;
    Profile profile;
    HttpClient http;
    SettingsForm settings;
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    Icon currentIcon;
    IntPtr currentHandle = IntPtr.Zero;
    string currentKey = "";
    bool busy, checking, closing;
    DateTime nextCheck = DateTime.MinValue;
    int failures;
    readonly PowerAlerts alerts = PowerAlerts.Load(Profile.Folder);

    public TrayApp(string appDir)
    {
        try { profile = Profile.Load(appDir, Profile.Folder); }
        catch (Exception)
        {
            MessageBox.Show("Could not read your settings. Check the files or enter a new profile.", "BatteryTray");
            profile = new Profile();
        }
        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("Open Electricity dashboard", null, delegate { OpenDashboard(); });
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);
        menu.Items.Add(new ToolStripMenuItem("Refresh now", null, delegate { Poll(); }));
        menu.Items.Add(new ToolStripMenuItem("Settings...", null, delegate { EditSettings(); }));
        menu.Items.Add(AlertMenu());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Check for updates...", null, delegate { CheckUpdates(false); }));
        var automatic = new ToolStripMenuItem("Automatically install stable updates") { Checked = Updates.Enabled };
        automatic.Click += delegate {
            if (!automatic.Checked && MessageBox.Show("Allow BatteryTray to install unsigned stable releases from GitHub " +
                "and restart automatically? Only enable this if you trust the publisher and the installation folder.",
                "BatteryTray", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            try { Updates.Set(!automatic.Checked); automatic.Checked = Updates.Enabled; }
            catch { MessageBox.Show("Cannot save update preferences.", "BatteryTray"); }
        };
        menu.Items.Add(automatic);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { Quit(); }));
        tray.ContextMenuStrip = menu;
        tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) OpenDashboard(); };

        tray.Visible = true;
        timer.Interval = PollMs;
        timer.Tick += delegate {
            Poll();
            if (DateTime.UtcNow >= nextCheck && automatic.Checked && settings == null && !checking)
            {
                nextCheck = DateTime.UtcNow.AddDays(1);
                CheckUpdates(true);
            }
        };
        timer.Start();
        Connect(profile);
        if (http == null) SynchronizationContext.Current.Post(delegate { EditSettings(); }, null);
    }

    ToolStripMenuItem AlertMenu()
    {
        var menu = new ToolStripMenuItem("Notifications");
        var grid = new ToolStripMenuItem("Grid loss and restoration") { Checked = alerts.Grid };
        grid.Click += delegate {
            SaveAlerts(!alerts.Grid, alerts.Threshold);
            grid.Checked = alerts.Grid;
        };
        menu.DropDownItems.Add(grid);
        var battery = new ToolStripMenuItem("Low battery");
        foreach (int value in PowerAlerts.Choices)
        {
            int threshold = value;
            var choice = new ToolStripMenuItem(value == 0 ? "Off" : value + "%") { Checked = value == alerts.Threshold };
            choice.Tag = threshold;
            choice.Click += delegate {
                SaveAlerts(alerts.Grid, threshold);
                foreach (ToolStripMenuItem item in battery.DropDownItems)
                    item.Checked = (int)item.Tag == alerts.Threshold;
            };
            battery.DropDownItems.Add(choice);
        }
        menu.DropDownItems.Add(battery);
        menu.DropDownItems.Add(new ToolStripMenuItem("Test notification", null, delegate {
            tray.ShowBalloonTip(6000, "BatteryTray", "Test notification. Your devices are unchanged.", ToolTipIcon.Info);
        }));
        return menu;
    }

    void SaveAlerts(bool grid, int threshold)
    {
        try { alerts.Save(Profile.Folder, grid, threshold); }
        catch { MessageBox.Show("Could not save notification preferences.", "BatteryTray"); }
    }

    async void CheckUpdates(bool automatic)
    {
        if (checking || settings != null || closing) return;
        checking = true;
        try
        {
            if (await Updates.Run(automatic, () => settings == null && !closing)) Quit();
        }
        catch
        {
            if (!closing)
                tray.ShowBalloonTip(7000, "BatteryTray",
                    "Update failed. Check GitHub access, release checksums and folder permissions.", ToolTipIcon.Warning);
        }
        finally { checking = false; }
    }

    void Connect(Profile next)
    {
        HttpClient previous = http;
        alerts.Reset();
        profile = next;
        http = next.Token.Length == 0 ? null : next.Client();
        if (previous != null) previous.Dispose();
        busy = false;
        failures = 0;
        Show(IconPainter.Grey, "?", http == null ? "Right-click -> Settings to connect" : "Connecting to Home Assistant...");
        Poll();
    }

    void EditSettings()
    {
        if (settings != null) { settings.Activate(); return; }
        using (settings = new SettingsForm(profile, false))
        {
            if (settings.ShowDialog() == DialogResult.OK) Connect(settings.Result);
        }
        settings = null;
    }

    async void Poll()
    {
        if (busy || http == null) return;
        busy = true;
        HttpClient client = http;
        try
        {
            using (var body = new StringContent(profile.Query(), Encoding.UTF8, "application/json"))
            using (var resp = await client.PostAsync(profile.Server + "/api/template", body))
            {
                string text = await resp.Content.ReadAsStringAsync();
                if (client != http) return;
                if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    failures = 0;
                    Show(IconPainter.Grey, "?", "Home Assistant rejected the token\nRight-click -> Settings");
                    return;
                }
                resp.EnsureSuccessStatusCode();
                failures = 0;
                Apply(text);
            }
        }
        catch (Exception)
        {
            if (client != http) return;
            // One missed poll is tolerated; after two, never keep showing a stale colour.
            failures++;
            if (failures >= 2)
                Show(IconPainter.Grey, "?", "Home Assistant unreachable\nsince " + DateTime.Now.AddMilliseconds(-PollMs).ToString("HH:mm"));
        }
        finally { if (client == http) busy = false; }
    }

    static double? Num(string s)
    {
        double v;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v)) return v;
        return null;
    }

    static string Dur(double minutes)
    {
        int m = (int)Math.Round(minutes);
        if (m < 60) return m + "m";
        return (m / 60) + "h " + (m % 60).ToString("00") + "m";
    }

    static string RuntimeForecast(DateTime utcNow, double runtimeH)
    {
        int minutes = (int)Math.Round(runtimeH * 60);
        string duration = Dur(minutes);

        DateTime today = utcNow.ToLocalTime().Date;
        DateTime end = utcNow.AddMinutes(minutes).ToLocalTime();
        string day = end.ToString("d MMM", CultureInfo.InvariantCulture);
        if (end.Date == today) day = "today";
        else if (end.Date == today.AddDays(1)) day = "tomorrow";

        return "≈" + duration + " left · " + day + " " + end.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    // Keep both lines within the .NET Framework NotifyIcon limit of 63 characters.
    static string FormatTip(string[] p, string grid, int pct, DateTime utcNow)
    {
        double? runtimeH = p.Length > 2 ? Num(p[2]) : null;
        double? toFullMin = p.Length > 3 ? Num(p[3]) : null;
        double? battW = p.Length > 4 ? Num(p[4]) : null;

        if (runtimeH < 0 || runtimeH > 8760) runtimeH = null;
        if (toFullMin < 0 || toFullMin > 525600) toFullMin = null;
        string status = p.Length > 5 ? p[5].Trim() : "";
        // A template update can briefly lag behind the raw inverter state.
        string prefix = grid == "on" ? "On" : "Off";
        string since = status.StartsWith(prefix + " ", StringComparison.Ordinal)
            ? status.Substring(prefix.Length) : "";
        string tip = (grid == "on" ? "Grid on" : "GRID OFF") + since + " · " + pct + "%";
        if (grid == "off")
            return runtimeH == null ? tip : tip + "\n" + RuntimeForecast(utcNow, runtimeH.Value);

        if (pct >= 100) tip += " (full)";
        if (pct < 100 && toFullMin > 0 && (battW == null || battW < 0))
            tip += "\n" + (battW.HasValue ? "Charging " + (-battW.Value / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " kW · full in " : "Full in ") + Dur(toFullMin.Value);
        else if (runtimeH != null)
            tip += "\nBackup ≈ " + Dur(runtimeH.Value * 60);
        return tip;
    }

    public static void Preview(string file)
    {
        string[][] rows = {
            "on|76|12.34|61|-3800|On since 16:25".Split('|'),
            "off|72|17.25|||Off since 06:31".Split('|'),
            "on|100|22.2|0|0|On since 08:15".Split('|')
        };
        DateTime now = new DateTime(2026, 1, 15, 16, 0, 0, DateTimeKind.Local).ToUniversalTime();
        using (var bmp = new Bitmap(720, 372))
        using (var g = Graphics.FromImage(bmp))
        using (var font = new Font("Segoe UI", 22, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            g.Clear(Color.FromArgb(26, 31, 40));
            for (int i = 0; i < rows.Length; i++)
            {
                string[] data = rows[i];
                string tip = FormatTip(data, data[0], int.Parse(data[1]), now);
                if (tip.Length > 63 || (i == 1 && !tip.Contains("tomorrow 09:15")) ||
                    (i == 0 && !tip.Contains("1h 01m")) || (i == 2 && !tip.Contains("(full)")))
                    throw new InvalidOperationException("Unexpected tooltip");
                using (var icon = IconPainter.Draw(i == 1 ? IconPainter.Red : IconPainter.Green, data[1], 76))
                    g.DrawImageUnscaled(icon, 24, 24 + i * 124);
                g.DrawString(tip, font, Brushes.White, 127, 31 + i * 124);
            }
            bmp.Save(file, ImageFormat.Png);
        }
    }

    void Apply(string text)
    {
        string[] p = text.Trim().Split('|');
        string grid = p.Length > 0 ? p[0].Trim() : "";
        double? soc = p.Length > 1 ? Num(p[1]) : null;

        if (soc == null || soc < 0 || soc > 100 || (grid != "on" && grid != "off"))
        {
            Show(IconPainter.Grey, "?", "Inverter data unavailable");
            return;
        }

        int pct = (int)Math.Round(soc.Value);
        string label = pct.ToString(CultureInfo.InvariantCulture);
        Show(grid == "on" ? IconPainter.Green : IconPainter.Red, label,
            FormatTip(p, grid, pct, DateTime.UtcNow));
        string message = alerts.Observe(grid, soc.Value);
        if (message != "")
            tray.ShowBalloonTip(8000, "BatteryTray", message,
                grid == "off" || soc.Value <= alerts.Threshold ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    void Show(Color bg, string label, string tip)
    {
        if (tip.Length > 63) tip = tip.Substring(0, 63); // NotifyIcon.Text limit on .NET Framework
        tray.Text = tip;

        int size = Native.GetSystemMetrics(Native.SM_CXSMICON);
        if (size < 16) size = 16;
        string key = bg.ToArgb() + "|" + label + "|" + size;
        if (key == currentKey) return; // redraw only when something visible changed
        currentKey = key;

        IntPtr handle;
        using (Bitmap bmp = IconPainter.Draw(bg, label, size))
            handle = bmp.GetHicon();
        Icon icon = Icon.FromHandle(handle);
        tray.Icon = icon;

        // Icon.FromHandle does not own the handle: free the previous one explicitly.
        if (currentIcon != null) currentIcon.Dispose();
        if (currentHandle != IntPtr.Zero) Native.DestroyIcon(currentHandle);
        currentIcon = icon;
        currentHandle = handle;
    }

    void OpenDashboard()
    {
        try { Process.Start(profile.Server + profile.Dashboard); } catch { }
    }

    void Quit()
    {
        closing = true;
        if (settings != null) settings.Close();
        timer.Stop();
        if (http != null) http.Dispose();
        http = null;
        tray.Visible = false;
        tray.Dispose();
        ExitThread();
    }
}

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Native.SetProcessDPIAware();
        string appDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

        if (args.Length >= 4 && args[0] == "--render")
        {
            Color bg = args[1] == "on" ? IconPainter.Green : args[1] == "off" ? IconPainter.Red : IconPainter.Grey;
            int size = args.Length >= 5 ? int.Parse(args[4]) : Native.GetSystemMetrics(Native.SM_CXSMICON);
            using (Bitmap bmp = IconPainter.Draw(bg, args[2], size)) bmp.Save(args[3], ImageFormat.Png);
            return 0;
        }

        if (args.Length == 2 && args[0] == "--preview")
        {
            TrayApp.Preview(args[1]);
            return 0;
        }

        if (args.Length == 2 && args[0] == "--settings-preview")
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var demo = new Profile { Server = "https://home.example.org", Dashboard = "/energy" };
            using (var form = new SettingsForm(demo, true))
            {
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Show();
                form.ActiveControl = null;
                Application.DoEvents();
                Control panel = form.Controls[0];
                using (var bmp = new Bitmap(panel.Width, panel.Height))
                {
                    panel.DrawToBitmap(bmp, panel.ClientRectangle);
                    bmp.Save(args[1], ImageFormat.Png);
                }
            }
            return 0;
        }

        bool createdNew;
        using (var mutex = new Mutex(true, "Local\\InverterBatteryTray", out createdNew))
        {
            if (!createdNew)
            {
                if (args.Length != 1 || args[0] != "--updated") return 0;
                try { if (!mutex.WaitOne(TimeSpan.FromSeconds(15))) return 1; }
                catch (AbandonedMutexException) { /* The previous process has exited. */ }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            try { Application.Run(new TrayApp(appDir)); }
            catch (FormatException e) { MessageBox.Show(e.Message, "BatteryTray"); return 1; }
        }
        return 0;
    }
}
