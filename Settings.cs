using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed class Profile
{
    internal static readonly string[] Keys = { "grid", "soc", "runtime", "charge", "power", "status" };
    public string[] Ids = { "binary_sensor.inverter_grid", "sensor.inverter_battery",
        "sensor.inverter_battery_runtime", "sensor.inverter_battery_time_to_full",
        "sensor.inverter_battery_power", "sensor.last_grid_outage" };
    const string DefaultServer = "http://homeassistant:8123";
    public string Server = DefaultServer, Dashboard = "/", Token = "";
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BatteryTray");

    public static string Normalize(string value)
    {
        Uri uri;
        string raw = value.Trim().TrimEnd('/');
        if (!Uri.TryCreate(raw, UriKind.Absolute, out uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https") || uri.Host.Length == 0 ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            raw.IndexOfAny(new char[] { '\\', '\r', '\n' }) >= 0)
            throw new FormatException("Enter an HTTP or HTTPS server address without credentials or query parameters.");
        return uri.AbsoluteUri.TrimEnd('/');
    }

    public void Validate()
    {
        Server = Normalize(Server);
        if (!Regex.IsMatch(Dashboard, @"^/(?!/)[a-zA-Z0-9/_-]*\z"))
            throw new FormatException("Dashboard must be a local path beginning with /.");
        for (int i = 0; i < Ids.Length; i++)
            if (!(i >= 2 && Ids[i] == "") && !Regex.IsMatch(Ids[i], @"^[a-z][a-z0-9_]*\.[a-z0-9_]+\z"))
                throw new FormatException("Enter a valid entity ID for " + Keys[i] + ".");
    }

    public static string ResolveToken(string server, string entered, Profile previous)
    {
        string value = entered.Trim();
        if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) value = value.Substring(7).Trim();
        if (value == "" && Normalize(server) == previous.Server) value = previous.Token;
        if (String.IsNullOrEmpty(value) || Regex.IsMatch(value, @"[^A-Za-z0-9._-]"))
            throw new FormatException("Enter a token for this server. A saved token cannot move to another server.");
        return value;
    }

    public string Query()
    {
        Validate();
        string[] parts = Array.ConvertAll(Ids, id => id == "" ? "" : "{{ states('" + id + "') }}");
        return "{\"template\":\"" + string.Join("|", parts) + "\"}";
    }

    public static void CheckReadings(string response)
    {
        string[] parts = response.Trim().Split('|');
        double charge;
        if (parts.Length < 2 || (parts[0] != "on" && parts[0] != "off"))
            throw new FormatException("Grid availability needs an on/off reading.");
        if (!Double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out charge) ||
            Double.IsNaN(charge) || charge < 0 || charge > 100)
            throw new FormatException("Battery charge needs a reading between 0 and 100.");
    }

    public HttpClient Client()
    {
        var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false });
        client.Timeout = TimeSpan.FromSeconds(8);
        client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
        return client;
    }

    public static Profile Legacy(string dir)
    {
        var p = new Profile();
        string url = Path.Combine(dir, "url.txt");
        if (File.Exists(url) && File.ReadAllText(url).Trim() != "") p.Server = File.ReadAllText(url);
        string ini = Path.Combine(dir, "settings.ini");
        if (File.Exists(ini))
        {
            foreach (string row in File.ReadAllLines(ini))
            {
                string line = row.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int sep = line.IndexOf('=');
                if (sep <= 0) throw new FormatException("Expected key=value in settings.ini");
                string key = line.Substring(0, sep).Trim(), value = line.Substring(sep + 1).Trim();
                int index = Array.IndexOf(Keys, key);
                if (key == "dashboard") p.Dashboard = value;
                else if (index >= 0) p.Ids[index] = value;
                else throw new FormatException("Unknown setting in settings.ini");
            }
        }
        p.Validate();
        return p;
    }

    // Keep the server and its credential together, protected by the current Windows account.
    public void Save(string folder)
    {
        Validate();
        if (String.IsNullOrEmpty(Token) || Regex.IsMatch(Token, @"[^A-Za-z0-9._-]"))
            throw new FormatException("A token is required.");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "profile.dat");
        string temp = path + "." + Guid.NewGuid().ToString("N");
        byte[] data = Encoding.UTF8.GetBytes(Server + "\n" + Token + "\n" + Dashboard + "\n" + string.Join("\n", Ids));
        try
        {
            File.WriteAllBytes(temp, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    static string Decrypt(string path)
    {
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));
    }

    public static Profile Load(string dir, string folder)
    {
        string path = Path.Combine(folder, "profile.dat");
        if (!File.Exists(path))
        {
            Profile legacy = Legacy(dir);
            string tokenPath = Path.Combine(folder, "token.dat");
            // token.dat has no server binding. An editable URL file cannot authorize a new destination.
            if (legacy.Server == DefaultServer && File.Exists(tokenPath))
                legacy.Token = ResolveToken(legacy.Server, Decrypt(tokenPath), legacy);
            return legacy;
        }
        string[] parts = Decrypt(path).Split('\n');
        if (parts.Length != Keys.Length + 3) throw new FormatException("Invalid local profile.");
        Profile p = new Profile { Server = parts[0], Token = parts[1], Dashboard = parts[2] };
        Array.Copy(parts, 3, p.Ids, 0, Keys.Length);
        p.Validate();
        p.Token = ResolveToken(p.Server, p.Token, p);
        return p;
    }
}

static class StartupLink
{
    static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Inverter Battery Tray.lnk");

    public static bool Enabled { get { return File.Exists(PathName); } }

    public static void Set(bool enable)
    {
        if (Enabled == enable) return;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(PathName);
        if (enable)
        {
            link.TargetPath = Application.ExecutablePath;
            link.WorkingDirectory = Path.GetDirectoryName(Application.ExecutablePath);
            link.Save();
        }
        else if (String.Equals((string)link.TargetPath, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            File.Delete(PathName);
        else throw new IOException("This shortcut belongs to another copy of BatteryTray.");
    }
}

sealed class SettingsForm : Form
{
    readonly Profile current;
    readonly TextBox server = new TextBox(), token = new TextBox(), dashboard = new TextBox();
    readonly ComboBox[] sensors = new ComboBox[6];
    readonly CheckBox startup = new CheckBox();
    readonly Label message = new Label();
    readonly Button test = new Button(), save = new Button();
    readonly TableLayoutPanel layout = new TableLayoutPanel();
    readonly bool originalStartup;
    public Profile Result;
    static readonly Color Teal = Color.FromArgb(0, 103, 104);
    static readonly Color Ink = Color.FromArgb(25, 42, 59);

    Label Caption(string text, bool heading)
    {
        var label = new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, heading ? 12 : 5, 8, 5), ForeColor = heading ? Teal : Ink };
        if (heading) label.Font = new Font(Font, FontStyle.Bold);
        return label;
    }

    void Row(string name, Control input)
    {
        int index = layout.RowCount++;
        layout.Controls.Add(Caption(name, false), 0, index);
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(0, 3, 0, 3);
        input.AccessibleName = name;
        layout.Controls.Add(input, 1, index);
    }

    void Wide(Control control)
    {
        layout.Controls.Add(control, 0, layout.RowCount++);
        layout.SetColumnSpan(control, 2);
    }

    public SettingsForm(Profile profile, bool preview)
    {
        current = profile;
        Text = "BatteryTray settings";
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9);
        BackColor = Color.White;
        ForeColor = Ink;
        MinimizeBox = MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.None;
        float scale;
        using (Graphics graphics = CreateGraphics()) scale = graphics.DpiX / 96f;
        Func<int, int> px = n => (int)Math.Ceiling(n * scale);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        AutoScroll = true;
        MaximumSize = Screen.PrimaryScreen.WorkingArea.Size;
        layout.Padding = new Padding(22, 12, 22, 18);
        layout.AutoSize = true;
        layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        layout.ColumnCount = 2;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, px(146)));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, px(370)));
        var title = Caption("BatteryTray", false);
        title.Font = new Font("Segoe UI", 15, FontStyle.Bold);
        Wide(title);
        Wide(Caption("HOME ASSISTANT", true));
        server.Text = profile.Server;
        dashboard.Text = profile.Dashboard;
        token.UseSystemPasswordChar = true;
        Row("Server URL", server);
        Row("Access token", token);
        var help = new LinkLabel { Text = "Create a token", AutoSize = true, LinkColor = Teal, Margin = new Padding(0, 2, 8, 5) };
        help.LinkClicked += delegate {
            try { Process.Start(Profile.Normalize(server.Text) + "/profile/security"); }
            catch { Report("Check the server URL and open your profile in Home Assistant.", true); }
        };
        var hints = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        hints.Controls.Add(help);
        var note = Caption(profile.Token.Length == 0 ? "Use a long-lived access token." : "Leave blank to keep your saved token.", false);
        note.Margin = new Padding(0, 2, 0, 5);
        hints.Controls.Add(note);
        Wide(hints);
        Row("Dashboard path", dashboard);
        Wide(Caption("ENTITIES", true));
        string[] names = { "Grid availability", "Battery charge (%)", "Runtime (hours)", "Time to full (min)", "Battery power (W)", "Grid status text" };
        for (int i = 0; i < sensors.Length; i++)
        {
            if (i == 2) Wide(Caption("Optional readings", true));
            sensors[i] = new ComboBox { Text = profile.Ids[i], MaxDropDownItems = 10,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
            Row(names[i], sensors[i]);
        }
        originalStartup = !preview && StartupLink.Enabled;
        startup.Checked = originalStartup;
        startup.Text = "Start BatteryTray when I sign in to Windows";
        startup.AutoSize = true;
        startup.Margin = new Padding(0, 12, 0, 6);
        Wide(startup);
        message.MaximumSize = new Size(px(516), 0);
        message.AutoSize = true;
        message.Margin = new Padding(0, 5, 0, 12);
        Report("Test the connection to load entity lists. You can also enter IDs manually.", false);
        Wide(message);
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
        test.Text = "Test connection";
        test.Width = px(146);
        test.Click += async delegate { await Discover(); };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = px(86) };
        save.Text = "Save settings";
        save.Width = px(128);
        save.BackColor = Teal;
        save.ForeColor = Color.White;
        save.FlatStyle = FlatStyle.Flat;
        save.Click += async delegate { await SaveProfile(); };
        foreach (Button b in new Button[] { test, cancel, save })
        {
            b.Margin = new Padding(0, 0, b == test ? px(140) : b == cancel ? px(10) : 0, 0);
            b.Height = px(32);
            buttons.Controls.Add(b);
        }
        Wide(buttons);
        AcceptButton = save;
        CancelButton = cancel;
        Controls.Add(layout);
        if (preview) Shown += delegate { server.SelectionLength = 0; };
    }

    void Report(string value, bool error)
    {
        message.ForeColor = error ? Color.Firebrick : Teal;
        message.Text = value;
    }

    Profile Read(bool complete)
    {
        Profile p = new Profile { Server = Profile.Normalize(server.Text), Dashboard = dashboard.Text.Trim() };
        p.Token = Profile.ResolveToken(p.Server, token.Text, current);
        for (int i = 0; i < sensors.Length; i++) p.Ids[i] = sensors[i].Text.Trim();
        if (complete) p.Validate();
        return p;
    }

    async Task Discover()
    {
        test.Enabled = save.Enabled = server.Enabled = token.Enabled = false;
        Report("Checking Home Assistant...", false);
        try
        {
            Profile p = Read(false);
            const string request = "{\"template\":\"{{ states | map(attribute='entity_id') | list | sort | join('|') }}\"}";
            using (var client = p.Client())
            using (var body = new StringContent(request, Encoding.UTF8, "application/json"))
            using (var response = await client.PostAsync(p.Server + "/api/template", body))
            {
                if (IsDisposed) return;
                if (!response.IsSuccessStatusCode)
                {
                    Report("Home Assistant returned HTTP " + (int)response.StatusCode + ". Check the server URL and token.", true);
                    return;
                }
                string text = await response.Content.ReadAsStringAsync();
                if (IsDisposed) return;
                var ids = new List<string>();
                foreach (string id in text.Trim().Split('|'))
                    if (Regex.IsMatch(id, @"^[a-z][a-z0-9_]*\.[a-z0-9_]+\z")) ids.Add(id);
                if (ids.Count == 0) { Report("No entity IDs returned. Check the server address.", true); return; }
                for (int i = 0; i < sensors.Length; i++)
                {
                    ComboBox box = sensors[i];
                    string value = box.Text;
                    box.BeginUpdate();
                    box.Items.Clear();
                    if (i >= 2) box.Items.Add("");
                    foreach (string id in ids)
                        if (i == 0 ? id.StartsWith("binary_sensor.") || id.StartsWith("input_boolean.") || id.StartsWith("switch.")
                                   : id.StartsWith("sensor.") || id.StartsWith("number.") || id.StartsWith("input_"))
                            box.Items.Add(id);
                    box.Text = value;
                    box.EndUpdate();
                }
                Report("Connected. " + ids.Count + " entities available. " +
                    (ids.Contains(sensors[0].Text) && ids.Contains(sensors[1].Text) ?
                    "Both required IDs found." : "Choose both required IDs."), false);
            }
        }
        catch (FormatException ex) { Report(ex.Message, true); }
        catch (Exception) { if (!IsDisposed) Report("Cannot connect. Check the server address and network.", true); }
        finally { if (!IsDisposed) test.Enabled = save.Enabled = server.Enabled = token.Enabled = true; }
    }

    async Task SaveProfile()
    {
        try
        {
            Profile p = Read(true);
            if (p.Ids[0] == p.Ids[1]) throw new FormatException("Choose two different required sensors.");
            layout.Enabled = false;
            Report("Checking grid and battery readings before saving...", false);
            using (var client = p.Client())
            using (var body = new StringContent(p.Query(), Encoding.UTF8, "application/json"))
            using (var response = await client.PostAsync(p.Server + "/api/template", body))
            {
                if (IsDisposed || !Visible) return;
                response.EnsureSuccessStatusCode();
                Profile.CheckReadings(await response.Content.ReadAsStringAsync());
            }
            if (IsDisposed || !Visible) return;
            if (startup.Checked != originalStartup) StartupLink.Set(startup.Checked);
            try { p.Save(Profile.Folder); }
            catch
            {
                if (startup.Checked != originalStartup) StartupLink.Set(originalStartup);
                throw;
            }
            Result = p;
            DialogResult = DialogResult.OK;
        }
        catch (FormatException ex) { Report(ex.Message, true); }
        catch (HttpRequestException) { Report("Connection failed. Check the server and token. Nothing saved.", true); }
        catch (TaskCanceledException) { Report("Connection timed out. Nothing saved.", true); }
        catch (Exception) { Report("Cannot save settings. Check access to the local profile and Startup folders.", true); }
        finally { if (!IsDisposed) layout.Enabled = true; }
    }
}
