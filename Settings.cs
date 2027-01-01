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

    static HttpClientHandler CreateHandler()
    {
        // The standalone .NET Framework executable otherwise offers only SSL 3.0 and TLS 1.0.
        return new HttpClientHandler {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            SslProtocols = System.Security.Authentication.SslProtocols.Tls12
        };
    }

    public HttpClient Client()
    {
        var client = new HttpClient(CreateHandler());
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

// Optional target time and load sensors. Kept outside profile.dat so older versions can still read it.
sealed class Autonomy
{
    public string Target = "input_datetime.grid_autonomy_target", Schedule = "", House = "", Energy = "";
    public string[] Loads = new string[0];
    const string FileName = "autonomy.ini";
    const string Entity = @"^[a-z][a-z0-9_]*\.[a-z0-9_]+\z";
    const string Clock = "([01][0-9]|2[0-3]):[0-5][0-9]";

    public static string[] ParseLoads(string text)
    {
        var ids = new List<string>();
        foreach (string part in text.Split(new char[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            if (!ids.Contains(part)) ids.Add(part);
        return ids.ToArray();
    }

    public void Validate()
    {
        if (Regex.IsMatch(Target, @"^[0-9]:[0-5][0-9]\z")) Target = "0" + Target;
        if (Target != "" && !Regex.IsMatch(Target, "^" + Clock + @"\z") &&
            !Regex.IsMatch(Target, @"^(input_datetime|time)\.[a-z0-9_]+\z"))
            throw new FormatException("Target time must be HH:MM or a time-only input_datetime helper.");
        if (Schedule != "" && !Regex.IsMatch(Schedule, @"^sensor\.[a-z0-9_]+\z"))
            throw new FormatException("Enter the ID of the Electricity sensor from Yasno Outages.");
        if (House != "" && !Regex.IsMatch(House, Entity))
            throw new FormatException("Enter a valid entity ID for house load.");
        if (Energy != "" && !Regex.IsMatch(Energy, Entity))
            throw new FormatException("Enter a valid entity ID for usable energy.");
        if (Loads.Length > 20) throw new FormatException("List up to 20 noncritical loads.");
        foreach (string id in Loads)
            if (!Regex.IsMatch(id, Entity))
                throw new FormatException("Separate noncritical load entity IDs with commas.");
    }

    public static Autonomy Load(string folder)
    {
        try
        {
            var plan = new Autonomy();
            foreach (string line in File.ReadAllLines(Path.Combine(folder, FileName)))
            {
                int sep = line.IndexOf('=');
                if (sep <= 0) continue;
                string key = line.Substring(0, sep).Trim(), value = line.Substring(sep + 1).Trim();
                if (key == "target") plan.Target = value;
                else if (key == "schedule") plan.Schedule = value;
                else if (key == "house") plan.House = value;
                else if (key == "energy") plan.Energy = value;
                else if (key == "loads") plan.Loads = ParseLoads(value);
            }
            plan.Validate();
            return plan;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (FormatException) { }
        return new Autonomy();
    }

    // Keep the exact previous file until the protected profile has also been saved.
    public void SaveWithProfile(string folder, Profile profile)
    {
        Validate();
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, FileName);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        string backup = temp + ".bak";
        bool replace = File.Exists(path);
        try
        {
            File.WriteAllLines(temp, new string[] {
                "target=" + Target, "schedule=" + Schedule, "house=" + House, "energy=" + Energy, "loads=" + string.Join(",", Loads)
            });
            if (replace) File.Replace(temp, path, backup);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }

        try { profile.Save(folder); }
        catch
        {
            if (replace) File.Replace(backup, path, null);
            else File.Delete(path);
            throw;
        }
        // Both files are committed. A cleanup failure must not roll back the startup option.
        if (replace)
        {
            try { File.Delete(backup); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static string Read(string id)
    {
        return id == "" ? "none" : "[states('" + id + "'), state_attr('" + id + "', 'unit_of_measurement'), " +
            "state_attr('" + id + "', 'friendly_name') or '" + id + "']";
    }

    // Raw states of all sensors on the device of the configured one. Advice decides which of them to trust.
    static string ReadSchedule(string id)
    {
        return "{% set ns = namespace(s=[]) %}{% for e in device_entities(device_id('" + id + "')) %}" +
            "{% set ns.s = ns.s + [[e, states(e), state_attr(e, 'icon')]] %}{% endfor %}";
    }

    // Home Assistant resolves the next occurrence, so its time zone and daylight saving rules apply.
    // fold picks the first or second pass of a repeated hour. The two come in reverse order only for a time that
    // the clocks skip. Timestamps are compared because local times in the same zone compare without their offsets.
    public string Query(Profile profile)
    {
        profile.Validate();
        Validate();
        if (Target == "" && Schedule == "") throw new FormatException("No target time.");
        string time = Target == "" || Target.IndexOf(':') > 0 ? "'" + Target + "'" : "states('" + Target + "')";
        return "{\"template\":\"{% set t = " + time + " %}" +
            "{% set ok = t | regex_match('^" + Clock + "(:[0-5][0-9])?$') %}" +
            "{% set n = now() %}{% set r = namespace(target=none, skipped=none) %}" +
            "{% for day in [0, 1] if ok %}{% if r.target is none and r.skipped is none %}" +
            "{% set d = today_at(t) + timedelta(days=day) %}" +
            "{% set a = as_timestamp(d.replace(fold=0)) %}{% set b = as_timestamp(d.replace(fold=1)) %}" +
            "{% if a <= b %}{% set r.target = a if a > as_timestamp(n) else b if b > as_timestamp(n) else none %}" +
            "{% elif d.replace(tzinfo=none) > n.replace(tzinfo=none) %}{% set r.skipped = d.date() | string %}{% endif %}" +
            "{% endif %}{% endfor %}" +
            (Schedule == "" ? "" : ReadSchedule(Schedule)) +
            "{{ {'now': as_timestamp(n), 'raw': t, 'target': r.target, 'skipped': r.skipped, " +
            "'runtime': " + Read(profile.Ids[2]) + ", 'battery': " + Read(profile.Ids[4]) + ", " +
            "'house': " + Read(House) + ", 'energy': " + Read(Energy) + ", " +
            (Schedule == "" ? "" : "'schedule': {'state': states('" + Schedule + "'), " +
                "'end': state_attr('" + Schedule + "', 'event_end'), 'sensors': ns.s}, ") +
            "'loads': [" + string.Join(", ", Array.ConvertAll(Loads, id => Read(id))) + "]} | to_json }}\"}";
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
    readonly ComboBox target = new ComboBox(), schedule = new ComboBox(), house = new ComboBox(), energy = new ComboBox();
    readonly TextBox loads = new TextBox();
    readonly CheckBox startup = new CheckBox();
    readonly Label message = new Label();
    readonly Button test = new Button(), save = new Button();
    readonly TableLayoutPanel layout = new TableLayoutPanel();
    readonly bool originalStartup;
    public Profile Result;
    public Autonomy Plan;
    static readonly Color Teal = Color.FromArgb(0, 103, 104);
    static readonly Color Ink = Color.FromArgb(25, 42, 59);

    Label Caption(string text, bool heading)
    {
        var label = new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, heading ? 6 : 3, 8, heading ? 2 : 3), ForeColor = heading ? Teal : Ink };
        if (heading) label.Font = new Font(Font, FontStyle.Bold);
        return label;
    }

    void Row(string name, Control input)
    {
        int index = layout.RowCount++;
        layout.Controls.Add(Caption(name, false), 0, index);
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(0, 1, 0, 1);
        input.AccessibleName = name;
        layout.Controls.Add(input, 1, index);
    }

    void Wide(Control control)
    {
        layout.Controls.Add(control, 0, layout.RowCount++);
        layout.SetColumnSpan(control, 2);
    }

    void Choice(string name, ComboBox box, string value)
    {
        box.Text = value;
        box.MaxDropDownItems = 10;
        box.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        box.AutoCompleteSource = AutoCompleteSource.ListItems;
        Row(name, box);
    }

    static void Fill(ComboBox box, List<string> ids, params string[] prefixes)
    {
        string value = box.Text;
        box.BeginUpdate();
        box.Items.Clear();
        box.Items.Add("");
        foreach (string id in ids)
            if (Array.Exists(prefixes, prefix => id.StartsWith(prefix, StringComparison.Ordinal))) box.Items.Add(id);
        box.Text = value;
        box.EndUpdate();
    }

    // Scroll vertically on a small screen, with room for the scrollbar so that nothing is cut off at the side.
    void FitScreen(Size area)
    {
        MaximumSize = area;
        bool scroll = layout.PreferredSize.Height + Height - ClientSize.Height > area.Height;
        Padding = new Padding(0, 0, scroll ? SystemInformation.VerticalScrollBarWidth : 0, 0);
    }

    public SettingsForm(Profile profile, Autonomy plan, bool preview)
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
        layout.Padding = new Padding(22, 8, 22, 12);
        layout.AutoSize = true;
        layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        layout.ColumnCount = 2;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, px(146)));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, px(370)));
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
        Wide(Caption("Autonomy target (optional, read-only)", true));
        Choice("Target time or helper", target, plan.Target);
        Choice("Yasno Outages sensor", schedule, plan.Schedule);
        Choice("House load (W, kW)", house, plan.House);
        Choice("Usable energy (kWh)", energy, plan.Energy);
        loads.Text = string.Join(", ", plan.Loads);
        Row("Noncritical loads", loads);
        var hint = Caption("Power sensors for loads you can switch off yourself, separated by commas.", false);
        hint.Margin = Padding.Empty;
        Wide(hint);
        originalStartup = !preview && StartupLink.Enabled;
        startup.Checked = originalStartup;
        startup.Text = "Start BatteryTray when I sign in to Windows";
        startup.AutoSize = true;
        startup.Margin = new Padding(0, 6, 0, 3);
        Wide(startup);
        message.MaximumSize = new Size(px(516), 0);
        message.AutoSize = true;
        message.Margin = new Padding(0, 3, 0, 8);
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
        FitScreen(Screen.PrimaryScreen.WorkingArea.Size);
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

    Autonomy ReadPlan()
    {
        var plan = new Autonomy { Target = target.Text.Trim(), Schedule = schedule.Text.Trim(), House = house.Text.Trim(),
            Energy = energy.Text.Trim(), Loads = Autonomy.ParseLoads(loads.Text) };
        plan.Validate();
        return plan;
    }

    // All entity IDs, then the Electricity sensors of Yasno Outages. Their IDs depend on the address and language.
    const string DiscoverQuery = "{\"template\":\"{{ states | map(attribute='entity_id') | list | sort | join('|') }}#" +
        "{% for e in integration_entities('yasno_outages') | sort if 'outage' in (state_attr(e, 'options') or []) %}{{ e }}|{% endfor %}\"}";

    static List<string> ParseIds(string text)
    {
        var ids = new List<string>();
        foreach (string id in text.Trim().Split('|'))
            if (Regex.IsMatch(id, @"^[a-z][a-z0-9_]*\.[a-z0-9_]+\z")) ids.Add(id);
        return ids;
    }

    async Task Discover()
    {
        test.Enabled = save.Enabled = server.Enabled = token.Enabled = false;
        Report("Checking Home Assistant...", false);
        try
        {
            Profile p = Read(false);
            using (var client = p.Client())
            using (var body = new StringContent(DiscoverQuery, Encoding.UTF8, "application/json"))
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
                string[] lists = text.Split('#');
                List<string> ids = ParseIds(lists[0]);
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
                Fill(target, ids, "input_datetime.", "time.");
                Fill(schedule, ParseIds(lists.Length > 1 ? lists[1] : ""), "sensor.");
                Fill(house, ids, "sensor.", "number.", "input_number.");
                Fill(energy, ids, "sensor.", "number.", "input_number.");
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
            Autonomy plan = ReadPlan();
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
            try
            {
                plan.SaveWithProfile(Profile.Folder, p);
            }
            catch
            {
                if (startup.Checked != originalStartup) StartupLink.Set(originalStartup);
                throw;
            }
            Plan = plan;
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
