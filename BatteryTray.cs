// Inverter Battery Tray: a Windows tray icon for the Home Assistant inverter.
// Background: green = grid on, red = grid off (running on battery), grey = no data.
// Foreground: battery SOC %. Hover for details, left-click opens the Electricity dashboard.
//
// Build:  build.cmd   (uses the .NET Framework 4 compiler that ships with Windows)
// Token:  asked for on first start (or right-click -> Set token), stored outside this folder in
//         %LOCALAPPDATA%\BatteryTray\token.dat, encrypted with Windows DPAPI for the current user.
// URL:    optional url.txt next to the exe, default http://homeassistant:8123
// Test:   BatteryTray.exe --render on 69 out.png [size]   (draws the icon to a PNG and exits)

using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Inverter Battery Tray")]
[assembly: AssemblyProduct("Inverter Battery Tray")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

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

class TrayApp : ApplicationContext
{
    string DashboardPath = "/";
    const int PollMs = 10000;
    string TemplateJson;

    void Configure(string dir)
    {
        string[] keys = { "grid", "soc", "runtime", "charge", "power", "status" };
        string[] ids = { "binary_sensor.inverter_grid", "sensor.inverter_battery",
            "sensor.inverter_battery_runtime", "sensor.inverter_battery_time_to_full",
            "sensor.inverter_battery_power", "sensor.last_grid_outage" };
        string path = Path.Combine(dir, "settings.ini");
        if (File.Exists(path))
        {
            foreach (string row in File.ReadAllLines(path))
            {
                string line = row.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int sep = line.IndexOf('=');
                if (sep <= 0) throw new FormatException("Expected key=value in settings.ini");
                string key = line.Substring(0, sep).Trim();
                string value = line.Substring(sep + 1).Trim();
                if (key == "dashboard" && Regex.IsMatch(value, @"^/[a-zA-Z0-9/_-]*$"))
                {
                    DashboardPath = value;
                    continue;
                }
                int i = Array.IndexOf(keys, key);
                if (i < 0 || !(i >= 2 && value == "") &&
                    !Regex.IsMatch(value, @"^[a-z][a-z0-9_]*\.[a-z0-9_]+$"))
                    throw new FormatException("Invalid setting: " + key);
                ids[i] = value;
            }
        }
        string[] parts = Array.ConvertAll(ids, id => id == "" ? "" : "{{ states('" + id + "') }}");
        TemplateJson = "{\"template\": \"" + string.Join("|", parts) + "\"}";
    }

    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly HttpClient http;
    readonly string baseUrl;
    string token;

    Icon currentIcon;
    IntPtr currentHandle = IntPtr.Zero;
    string currentKey = "";
    bool busy;
    int failures;

    public TrayApp(string appDir)
    {
        baseUrl = ReadUrl(appDir);
        Uri server;
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out server) ||
            (server.Scheme != "http" && server.Scheme != "https") ||
            server.UserInfo != "" || server.Query != "" || server.Fragment != "")
            throw new FormatException("Invalid server in url.txt");
        Configure(appDir);
        token = ReadToken();

        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("Open Electricity dashboard", null, delegate { OpenDashboard(); });
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);
        menu.Items.Add(new ToolStripMenuItem("Refresh now", null, delegate { Poll(); }));
        menu.Items.Add(new ToolStripMenuItem("Set Home Assistant token...", null, delegate { AskAndSaveToken(); }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { Quit(); }));
        tray.ContextMenuStrip = menu;
        tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) OpenDashboard(); };

        var handler = new HttpClientHandler();
        handler.AllowAutoRedirect = false;
        handler.UseProxy = false; // Home Assistant is on the LAN
        http = new HttpClient(handler);
        http.Timeout = TimeSpan.FromSeconds(8);
        UseToken(token);

        Show(IconPainter.Grey, "?", token == null ? "No Home Assistant token\nRight-click -> Set token" : "Connecting to Home Assistant...");
        tray.Visible = true;

        timer.Interval = PollMs;
        timer.Tick += delegate { Poll(); };
        timer.Start();
        if (token == null) AskAndSaveToken(); else Poll();
    }

    void UseToken(string t)
    {
        token = t;
        http.DefaultRequestHeaders.Authorization = t == null ? null
            : new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", t);
    }

    void AskAndSaveToken()
    {
        string t = TokenDialog.Ask(baseUrl);
        if (string.IsNullOrEmpty(t)) return;
        try
        {
            byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(t), null, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(TokenFile));
            File.WriteAllBytes(TokenFile, enc);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not save the token: " + ex.Message, "Inverter Battery Tray");
            return;
        }
        UseToken(t);
        failures = 0;
        Poll();
    }

    static string ReadUrl(string dir)
    {
        string f = Path.Combine(dir, "url.txt");
        if (File.Exists(f))
        {
            string u = File.ReadAllText(f).Trim().TrimEnd('/');
            if (u.Length > 0) return u;
        }
        return "http://homeassistant:8123";
    }

    // Kept out of the app folder (which may be synced to the cloud) on purpose.
    static string TokenFile
    {
        get
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                "BatteryTray", "token.dat");
        }
    }

    static string ReadToken()
    {
        try
        {
            byte[] enc = File.ReadAllBytes(TokenFile);
            byte[] raw = ProtectedData.Unprotect(enc, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw).Trim();
        }
        catch { return null; }
    }

    async void Poll()
    {
        if (busy || token == null) return;
        busy = true;
        try
        {
            var body = new StringContent(TemplateJson, Encoding.UTF8, "application/json");
            HttpResponseMessage resp = await http.PostAsync(baseUrl + "/api/template", body);
            string text = await resp.Content.ReadAsStringAsync();
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                failures = 0;
                Show(IconPainter.Grey, "?", "Home Assistant rejected the token\nRight-click -> Set token");
                return;
            }
            if (!resp.IsSuccessStatusCode) throw new Exception("HTTP " + (int)resp.StatusCode);
            failures = 0;
            Apply(text);
        }
        catch (Exception)
        {
            // One missed poll is tolerated; after two, never keep showing a stale colour.
            failures++;
            if (failures >= 2)
                Show(IconPainter.Grey, "?", "Home Assistant unreachable\nsince " + DateTime.Now.AddMilliseconds(-PollMs).ToString("HH:mm"));
        }
        finally { busy = false; }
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
        try { Process.Start(baseUrl + DashboardPath); } catch { }
    }

    void Quit()
    {
        timer.Stop();
        tray.Visible = false;
        tray.Dispose();
        ExitThread();
    }
}

static class TokenDialog
{
    public static string Ask(string baseUrl)
    {
        using (var f = new Form())
        {
            float k;
            using (Graphics g = f.CreateGraphics()) k = g.DpiX / 96f;
            int w = (int)(460 * k);

            f.Text = "Inverter Battery Tray - Home Assistant token";
            f.Font = SystemFonts.MessageBoxFont;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.TopMost = true;
            f.AutoSize = true;
            f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            f.Padding = new Padding((int)(12 * k));

            var panel = new FlowLayoutPanel();
            panel.FlowDirection = FlowDirection.TopDown;
            panel.WrapContents = false;
            panel.AutoSize = true;
            panel.Dock = DockStyle.Fill;

            var info = new Label();
            info.AutoSize = true;
            info.MaximumSize = new Size(w, 0);
            info.Text = "Paste a Home Assistant long-lived access token.\n\n" +
                        "To create one: Home Assistant > your profile (bottom-left) > Security tab > " +
                        "Long-lived access tokens > Create token, name it e.g. \"Windows tray\", copy it.\n\n" +
                        "It is stored only on this PC, encrypted for your Windows account.";
            var link = new LinkLabel();
            link.AutoSize = true;
            link.Text = "Open " + baseUrl + "/profile/security";
            link.LinkClicked += delegate { try { Process.Start(baseUrl + "/profile/security"); } catch { } };
            link.Margin = new Padding(0, (int)(6 * k), 0, (int)(6 * k));

            var box = new TextBox();
            box.Width = w;
            box.UseSystemPasswordChar = true;

            var buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.AutoSize = true;
            buttons.Width = w;
            buttons.Margin = new Padding(0, (int)(10 * k), 0, 0);
            var cancel = new Button();
            cancel.Text = "Cancel";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.AutoSize = true;
            var ok = new Button();
            ok.Text = "Save";
            ok.DialogResult = DialogResult.OK;
            ok.AutoSize = true;
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            panel.Controls.Add(info);
            panel.Controls.Add(link);
            panel.Controls.Add(box);
            panel.Controls.Add(buttons);
            f.Controls.Add(panel);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            f.Shown += delegate { f.Activate(); box.Focus(); };

            if (f.ShowDialog() != DialogResult.OK) return null;
            string t = box.Text.Trim();
            if (t.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) t = t.Substring(7).Trim();
            return t.Length > 0 ? t : null;
        }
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

        bool createdNew;
        using (var mutex = new Mutex(true, "Local\\InverterBatteryTray", out createdNew))
        {
            if (!createdNew) return 0; // already running
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            try { Application.Run(new TrayApp(appDir)); }
            catch (FormatException e) { MessageBox.Show(e.Message, "BatteryTray"); return 1; }
        }
        return 0;
    }
}
