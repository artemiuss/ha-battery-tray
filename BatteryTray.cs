// Inverter Battery Tray: a Windows tray icon for the Home Assistant inverter.
// Background: green = grid on, red = grid off (running on battery), grey = no data.
// Foreground: battery SOC %. Hover for details, left-click opens the Electricity dashboard.
//
// Build:  build.cmd   (uses the .NET Framework 4 compiler that ships with Windows)
// Setup: right-click -> Settings. See README for legacy configuration.
// Test:   BatteryTray.exe --render on 69 out.png [size]   (draws the icon to a PNG and exits)

using System;
using System.Collections;
using System.Collections.Generic;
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
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("Inverter Battery Tray")]
[assembly: AssemblyProduct("Inverter Battery Tray")]
[assembly: AssemblyVersion("0.8.3.0")]
[assembly: AssemblyFileVersion("0.8.3.0")]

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
    double lastCharge;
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
        // A threshold change is not a profile change. Keep the last grid state and
        // assess the next crossing relative to the last usable charge reading.
        if (Threshold != threshold) low = previous != null && threshold > 0 && lastCharge <= threshold;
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
        lastCharge = charge;

        string message = Grid && outage ? "Grid power lost." : Grid && restored ? "Grid power restored." : "";
        if (warn) message += (message == "" ? "" : " ") + "Low battery.";
        if (message == "") return "";
        return message + " Charge " + charge.ToString("0.#", CultureInfo.CurrentCulture) + "%.";
    }
}

// Read-only advice for lasting until a target time. Missing readings give no estimate, never a guess.
sealed class Advice
{
    public const string DefaultMenu = "Autonomy target";
    public bool HasTarget;
    public string Menu = DefaultMenu, Headline = "No autonomy estimate", Detail = "", Hint = "";

    public static Advice Empty(string reason)
    {
        return new Advice { Detail = reason };
    }

    static object Get(IDictionary<string, object> data, string key)
    {
        object value;
        return data.TryGetValue(key, out value) ? value : null;
    }

    static double? Number(object raw)
    {
        if (raw == null || raw is bool) return null;
        double value;
        string text = Convert.ToString(raw, CultureInfo.InvariantCulture);
        if (!Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
            Double.IsNaN(value) || Double.IsInfinity(value)) return null;
        return value;
    }

    // Readings are [state, unit, name]. Returns watts, watt-hours or hours; an unexpected unit is unusable.
    static double? Reading(object raw, string kind)
    {
        var parts = raw as IList;
        if (parts == null || parts.Count < 2) return null;
        double? value = Number(parts[0]);
        string unit = (parts[1] as string ?? "").Trim();
        double factor;
        switch (kind + ":" + unit)
        {
            case "power:": case "power:W": case "energy:Wh": case "time:": case "time:h": factor = 1; break;
            case "power:kW": case "energy:kWh": factor = 1000; break;
            case "power:MW": case "energy:MWh": factor = 1000000; break;
            case "time:d": factor = 24; break;
            case "time:min": factor = 1 / 60d; break;
            case "time:s": factor = 1 / 3600d; break;
            default: return null;
        }
        double? result = value * factor;
        return result.HasValue && Double.IsInfinity(result.Value) ? null : result;
    }

    // Round reductions up and limits down so the displayed number never promises too much.
    static string Power(double watts, int direction)
    {
        double step = watts < 1000 ? 10 : 100, n = watts / step;
        n = direction > 0 ? Math.Ceiling(n - 1e-6) : direction < 0 ? Math.Floor(n + 1e-6) : Math.Round(n);
        watts = n * step;
        return watts < 1000 ? watts.ToString("0", CultureInfo.InvariantCulture) + " W"
            : (watts / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " kW";
    }

    static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    static DateTime Local(double epoch)
    {
        return Epoch.AddSeconds(epoch).ToLocalTime();
    }

    // Yasno publishes each Kyiv day separately, whatever time zones Windows and Home Assistant use.
    static DateTime KyivDay(double epoch)
    {
        return TimeZoneInfo.ConvertTimeFromUtc(Epoch.AddSeconds(epoch),
            TimeZoneInfo.FindSystemTimeZoneById("FLE Standard Time")).Date;
    }

    static double? Timestamp(string text)
    {
        DateTimeOffset time;
        if (text == null || !Regex.IsMatch(text, @"^[0-9-]{10}T[0-9:.]{8,16}(Z|[+-][0-9]{2}:[0-9]{2})\z") ||
            !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out time) ||
            time.UtcDateTime.Year < 2000 || time.UtcDateTime.Year > 2100) return null; // Date arithmetic must stay in range.
        return (time.UtcDateTime - Epoch).TotalSeconds;
    }

    // Rows are [entity ID, state, icon]. Templates cannot read translation keys, so recognize a sensor by the
    // integration's icon or by the usual end of its ID. A changed outage group leaves unavailable duplicates.
    static string Sensor(IList rows, string key, string icon)
    {
        string found = null;
        foreach (object raw in rows)
        {
            var row = raw as IList;
            if (row == null || row.Count < 3) continue;
            string id = row[0] as string ?? "", state = row[1] as string ?? "";
            // The device also has calendars.
            if (!id.StartsWith("sensor.", StringComparison.Ordinal) || state == "" || state == "unavailable" ||
                (row[2] as string != icon && !id.EndsWith("_" + key, StringComparison.Ordinal))) continue;
            if (found != null) return null; // Two candidates: do not guess.
            found = state;
        }
        return found;
    }

    // The end of the scheduled outage that covers this moment, or null and the reason to keep the fixed time.
    static double? ScheduledReturn(object raw, double now, out string reason)
    {
        var data = raw as IDictionary<string, object>;
        IList rows = data == null ? null : Get(data, "sensors") as IList;
        string electricity = data == null ? null : Get(data, "state") as string;
        object current = data == null ? null : Get(data, "end"); // End of the current slot. Null outside the schedule.
        double? slot = Timestamp(current as string);
        string today = rows == null ? null : Sensor(rows, "status_today", "mdi:calendar-today");
        reason = "";
        if (String.IsNullOrEmpty(electricity) || electricity == "unavailable" || electricity == "unknown" || today == null ||
            (current != null && slot == null))
            reason = "The outage schedule is unavailable. Check the Yasno Outages sensors.";
        else if (today == "emergency_shutdowns") reason = "Emergency shutdowns suspend the outage schedule.";
        else if (today == "waiting_for_schedule") reason = "Today's outage schedule is not published yet.";
        else if (today != "schedule_applies" && today != "no_outages") reason = "The status of today's outage schedule is unknown.";
        if (reason != "") return null;

        // Outside a scheduled outage both times describe the next one. The sensors refresh every
        // few minutes, so also accept an outage that has just begun.
        double? start = Timestamp(Sensor(rows, "next_planned_outage", "mdi:calendar-remove"));
        double? end = Timestamp(Sensor(rows, "next_connectivity", "mdi:calendar-check"));
        if (today != "schedule_applies" || !(electricity == "outage" || (start <= now && start < end)))
            reason = "No outage is scheduled now.";
        else if (end == null) reason = "The outage schedule has no return time.";
        else if (end <= now) reason = "The scheduled return time has passed.";
        if (reason != "") return null;

        string tomorrow = Sensor(rows, "status_tomorrow", "mdi:calendar");
        DateTime day = KyivDay(now), last = KyivDay(end.Value - 1);
        bool applies = tomorrow == "schedule_applies";
        // After midnight the statuses can describe yesterday and today until Yasno and the sensors move on.
        // No sensor gives their date, so wait half an hour, or longer while the current slot is yesterday's.
        bool turning = KyivDay(now - 1800) != day || (slot <= now && KyivDay(slot.Value - 1) != day);
        // Until then even a confirmed "tomorrow" may be the day that has just begun, not the one after it.
        if (last == day && KyivDay(end.Value) != day && (turning || (!applies && tomorrow != "no_outages")))
            reason = "The scheduled outage reaches midnight and tomorrow's schedule is not confirmed.";
        else if (turning && !applies)
            reason = "The outage schedule may still describe yesterday.";
        else if (KyivDay(end.Value) > day.AddDays(1) || (last != day && (turning || !applies)))
            reason = "The scheduled outage continues into a day without a confirmed schedule.";
        return reason == "" ? end : null;
    }

    static string When(DateTime time, DateTime now)
    {
        string day = time.Date == now.Date ? "today" : time.Date == now.Date.AddDays(1) ? "tomorrow"
            : time.ToString("d MMM", CultureInfo.InvariantCulture);
        return day + " " + time.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    static string Names(List<KeyValuePair<string, double>> items, int limit)
    {
        var names = new List<string>();
        foreach (var item in items)
            if (names.Count < limit) names.Add(item.Key + " (" + Power(item.Value, 0) + ")");
        string text = string.Join(", ", names.ToArray());
        return items.Count > limit ? text + " and " + (items.Count - limit) + " more" : text;
    }

    // Suggest only loads the user listed: one that is big enough, otherwise the largest first.
    static string Suggest(IList readings, double? cut)
    {
        if (readings == null || readings.Count == 0) return "";
        var active = new List<KeyValuePair<string, double>>();
        int unusable = 0;
        foreach (object raw in readings)
        {
            double? watts = Reading(raw, "power");
            if (watts == null || watts < 0) { unusable++; continue; }
            if (watts < 10) continue;
            var parts = (IList)raw;
            string name = parts.Count > 2 ? (parts[2] as string ?? "").Trim() : "";
            if (name == "") name = "Unnamed load";
            if (name.Length > 40) name = name.Substring(0, 39) + "…";
            active.Add(new KeyValuePair<string, double>(name, watts.Value));
        }
        active.Sort((a, b) => b.Value.CompareTo(a.Value));

        string text = "";
        if (active.Count == 0)
            text = unusable < readings.Count ? "\nYour listed noncritical loads use little power now." : "";
        else if (cut == null)
            text = "\nLargest noncritical loads now: " + Names(active, 3) + ".";
        else
        {
            var chosen = new List<KeyValuePair<string, double>>();
            double saved = 0;
            // Ignore sub-microwatt arithmetic noise when an appliance covers the cut exactly.
            double required = cut.Value - 1e-6;
            int single = active.FindLastIndex(item => item.Value >= required);
            if (single >= 0) { chosen.Add(active[single]); saved = active[single].Value; }
            else foreach (var item in active)
            {
                if (saved >= required) break;
                chosen.Add(item);
                saved += item.Value;
            }
            text = "\nConsider switching off: " + Names(chosen, 5) + ".";
            if (saved < required)
                text += "\nThat saves about " + Power(saved, -1) + ". Find another " + Power(cut.Value - saved, 1) + " elsewhere.";
        }
        if (unusable > 0) text += "\nNoncritical loads without a usable watt reading: " + unusable + ".";
        return text;
    }

    static Advice Create(bool gridOn, string lead, string tail, string menu, string headline, string detail, string hint)
    {
        return new Advice {
            HasTarget = true,
            Menu = lead + ": " + menu,
            Headline = gridOn ? "If the grid failed now: " + Char.ToLowerInvariant(headline[0]) + headline.Substring(1) : headline,
            Detail = detail,
            Hint = gridOn || hint == "" ? "" : hint + tail
        };
    }

    public static Advice Evaluate(string json, bool gridOn)
    {
        var data = new JavaScriptSerializer().DeserializeObject(json) as IDictionary<string, object>;
        double? now = data == null ? null : Number(Get(data, "now"));
        if (now == null) throw new FormatException("Unexpected autonomy response.");
        double? target = Number(Get(data, "target")), scheduled = null;
        bool optional = data.ContainsKey("schedule"); // Without the option every text stays as it was.
        string reason = "The outage schedule is used only while the grid is off.";
        if (optional && !gridOn) scheduled = ScheduledReturn(Get(data, "schedule"), now.Value, out reason);
        string why = optional ? "\n" + reason : "";
        if (scheduled != null) target = scheduled;
        if (target == null)
        {
            string state = Get(data, "raw") as string ?? "";
            DateTime day;
            if (DateTime.TryParseExact(Get(data, "skipped") as string, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                string gap = (state.Length > 5 ? state.Substring(0, 5) : state) + " does not exist on " + day.ToString("d MMM", CultureInfo.InvariantCulture);
                Advice skipped = Empty(gap + " because the clocks go forward. Choose a different target time until then." + why);
                skipped.Menu = "Target " + gap;
                return skipped;
            }
            return Empty(state == "" || state == "unknown" || state == "unavailable"
                ? "No target time is available. Create the time-only helper input_datetime.grid_autonomy_target " +
                  "in Home Assistant, or enter a time such as 08:00 in Settings." + why
                : "The target helper must hold a time without a date, for example 08:00." + why);
        }
        // The next occurrence is at most 24 hours away, or 25 when daylight saving time ends.
        // A scheduled outage can also cover tomorrow.
        double needed = (target.Value - now.Value) / 3600;
        if (needed <= 0 || (scheduled == null && needed > 25.1))
            return Empty("The target time from Home Assistant is not usable." + why);

        DateTime start = Local(now.Value), end = Local(target.Value);
        // A scheduled return a day or more away needs its day, or it reads as today.
        bool far = scheduled != null && needed >= 24;
        string clock = far ? When(end, start) : end.ToString("HH:mm", CultureInfo.InvariantCulture);
        string lead = (gridOn ? "If the grid fails, until " : scheduled != null ? "Until scheduled return " : "Until ") + clock;
        string tail = (scheduled != null ? ", due " : " for ") + clock; // Short, to fit the tooltip.
        string until = (far ? "the scheduled return " : scheduled != null ? "the scheduled return at " : "") + clock;
        string goal = "\nTarget: " + When(end, start) + ", " + TrayApp.Dur(needed * 60) + " away." +
            (scheduled != null ? "\nSource: outage schedule. Power may return earlier or later."
                : optional ? "\nSource: fixed time. " + reason : "");
        double? runtime = Reading(Get(data, "runtime"), "time");
        double? battery = Reading(Get(data, "battery"), "power");
        double? house = Reading(Get(data, "house"), "power");
        double? energy = Reading(Get(data, "energy"), "energy");
        if (runtime < 0 || runtime > 8760) runtime = null;
        if (house < 1) house = null;
        if (energy < 0) energy = null;

        if (!gridOn && battery <= 0)
            return Create(gridOn, lead, tail, "battery not discharging", "The battery is not discharging",
                "Another source covers the load, so there is nothing to cut right now. Advice returns when the battery starts to discharge." +
                (optional ? goal : ""), "");

        // During an outage the battery reading already accounts for solar. On grid only the house load is relevant.
        double? drain = !gridOn && battery >= 1 ? battery : house;
        bool derived = runtime == null && energy != null && drain != null;
        if (derived) runtime = energy / drain;
        if (runtime == null || runtime > 8760)
            return Create(gridOn, lead, tail, "no estimate", "No estimate until " + until,
                "This needs a runtime reading, or usable energy in Wh or kWh together with a load in W or kW." +
                (optional ? goal : ""), "");

        string detail = (derived ? "Estimated runtime from usable energy, before conversion losses: ≈" : "Runtime forecast: ≈") +
            TrayApp.Dur(runtime.Value * 60) + ", until " + When(Local(now.Value + runtime.Value * 3600), start) +
            "." + goal;
        const string note = "\n\nAssumes the battery keeps discharging at a steady rate. BatteryTray never switches your devices.";

        // Another source, usually solar, covers the part of the house load that the battery does not.
        double other = !gridOn && battery >= 1 && house != null ? house.Value - battery.Value : 0;
        bool shared = other >= Math.Max(50, house.GetValueOrDefault() * 0.1);
        if (shared)
            detail += "\nOther sources cover about " + Power(other, 0) + " now. If they stop, the battery must supply that too.";

        if (runtime >= needed)
        {
            double spare = runtime.Value - needed;
            return spare < needed * 0.1
                ? Create(gridOn, lead, tail, "just enough", "Just enough battery until " + until, detail + "\nAvoid adding load." + note, "")
                : Create(gridOn, lead, tail, "on track", "Enough battery until " + until,
                    detail + "\nAbout " + TrayApp.Dur(spare * 60) + " to spare." + note, "");
        }

        double share = runtime.Value / needed;
        // Usable energy gives a true average limit. Otherwise scale the current load by the forecast.
        double? budget = energy != null ? energy / needed : drain * share;
        // A short runtime at the current load does not rule out the target. Without a limit in watts it is the only sign.
        if (budget == null ? share < 0.02 : budget < 10)
            return Create(gridOn, lead, tail, "out of reach", Char.ToUpperInvariant(until[0]) + until.Substring(1) + " is out of reach on battery alone",
                detail + "\nReducing load will extend the runtime but cannot cover the whole period." + note, "");

        if (budget == null || drain == null)
        {
            // Never ask for 100% while some load is still allowed.
            string percent = Math.Min(99, Math.Ceiling((1 - share) * 100 - 1e-6)).ToString("0", CultureInfo.InvariantCulture) + "%";
            string limit = budget == null ? "" : "\nKeep the average load below " + Power(budget.Value, -1) + ".";
            return Create(gridOn, lead, tail, "cut load by " + percent, "Cut the load by about " + percent + " to last until " + until,
                detail + limit + Suggest(Get(data, "loads") as IList, null) + note, "cut " + percent);
        }

        double cut = drain.Value - budget.Value;
        if (shared)
        {
            // A whole-house limit would hold only while the other source lasts, so limit the battery instead.
            string discharge = "\nKeep the average battery discharge below " + Power(budget.Value, -1) + ". Now " + Power(drain.Value, 0) + ".";
            return cut <= 0
                ? Create(gridOn, lead, tail, "battery below " + Power(budget.Value, -1), "Keep battery discharge below " + Power(budget.Value, -1) + " to last until " + until,
                    detail + discharge + note, "")
                : Create(gridOn, lead, tail, "cut at least " + Power(cut, 1), "Cut at least " + Power(cut, 1) + " to last until " + until,
                    detail + discharge + Suggest(Get(data, "loads") as IList, cut) + note, "");
        }
        double load = house ?? drain.Value, allowed = load - cut;
        if (allowed < 10) { load = drain.Value; allowed = budget.Value; }
        if (cut <= 0)
            return Create(gridOn, lead, tail, "stay below " + Power(allowed, -1), "Keep the load below " + Power(allowed, -1) + " to last until " + until,
                detail + "\nThe load is " + Power(load, 0) + " now, but the forecast expects higher use." + note,
                "max " + Power(allowed, -1));
        return Create(gridOn, lead, tail, "cut " + Power(cut, 1), "Cut about " + Power(cut, 1) + " to last until " + until,
            detail + "\nKeep the average load below " + Power(allowed, -1) + ". Now " + Power(load, 0) + "." +
            Suggest(Get(data, "loads") as IList, cut) + note, "cut " + Power(cut, 1));
    }

    // Synthetic outage for the preview: 22:00, 6 of 10 hours covered.
    public static Advice Sample()
    {
        double now = (new DateTime(2026, 1, 15, 22, 0, 0, DateTimeKind.Local).ToUniversalTime() -
            new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        return Evaluate("{\"now\":" + now.ToString("0", CultureInfo.InvariantCulture) +
            ",\"target\":" + (now + 36000).ToString("0", CultureInfo.InvariantCulture) +
            ",\"runtime\":[\"6\",\"h\"],\"battery\":[\"500\",\"W\"],\"house\":[\"0.5\",\"kW\"],\"energy\":[\"3\",\"kWh\"]," +
            "\"loads\":[[\"140\",\"W\",\"Dehumidifier\"],[\"90\",\"W\",\"Aquarium light\"]]}", false);
    }

    // Replace the end time in an outage tooltip with the action, if it fits the 63-character limit.
    public static string Tooltip(string tip, string hint)
    {
        int left = tip.LastIndexOf(" left · ", StringComparison.Ordinal);
        if (hint == "" || left < 0) return tip;
        string result = tip.Substring(0, left) + " left · " + hint;
        return result.Length <= 63 ? result : tip;
    }
}

sealed class AdviceForm : Form
{
    readonly Label headline = new Label(), detail = new Label();

    public AdviceForm(Advice advice, Action configure)
    {
        Text = "BatteryTray autonomy target";
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9);
        BackColor = Color.White;
        ForeColor = Color.FromArgb(25, 42, 59);
        MinimizeBox = MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        float scale;
        using (Graphics graphics = CreateGraphics()) scale = graphics.DpiX / 96f;
        Func<int, int> px = n => (int)Math.Ceiling(n * scale);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(px(20), px(16), px(20), px(16)) };
        headline.Font = new Font("Segoe UI", 12, FontStyle.Bold);
        foreach (Label label in new Label[] { headline, detail })
        {
            label.AutoSize = true;
            label.UseMnemonic = false; // Friendly names may contain an ampersand.
            label.MinimumSize = new Size(px(440), 0);
            label.MaximumSize = new Size(px(440), 0);
            label.Margin = new Padding(0, 0, 0, px(12));
            layout.Controls.Add(label);
        }
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var settings = new Button { Text = "Settings...", Width = px(100), Height = px(30), Margin = new Padding(0, 0, px(10), 0) };
        settings.Click += delegate { configure(); };
        var close = new Button { Text = "Close", Width = px(86), Height = px(30), Margin = Padding.Empty };
        close.Click += delegate { Close(); };
        buttons.Controls.Add(settings);
        buttons.Controls.Add(close);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        CancelButton = close;
        Display(advice);
    }

    public void Display(Advice advice)
    {
        if (headline.Text != advice.Headline) headline.Text = advice.Headline;
        if (detail.Text != advice.Detail) detail.Text = advice.Detail;
    }
}

// Tolerate one miss, then report the start of this outage until the next successful poll.
sealed class PollFailures
{
    DateTime? first;

    public void Reset() { first = null; }

    public DateTime? Record(DateTime now)
    {
        if (first.HasValue) return first;
        first = now;
        return null;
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
    readonly PollFailures failures = new PollFailures();
    readonly PowerAlerts alerts = PowerAlerts.Load(Profile.Folder);
    Autonomy autonomy = Autonomy.Load(Profile.Folder);
    Advice advice = Advice.Empty("");
    AdviceForm adviceForm;
    readonly ToolStripMenuItem adviceItem;
    DateTime nextAdvice = DateTime.MinValue;
    string grid = "", baseTip = ""; // Empty grid means there is no current inverter reading.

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
        adviceItem = new ToolStripMenuItem(Advice.DefaultMenu, null, delegate { ShowAdvice(); });
        menu.Items.Add(adviceItem);
        menu.Items.Add(new ToolStripMenuItem("Refresh now", null, delegate { nextAdvice = DateTime.MinValue; Poll(); }));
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
        failures.Reset();
        nextAdvice = DateTime.MinValue;
        ClearAdvice();
        Show(IconPainter.Grey, "?", http == null ? "Right-click -> Settings to connect" : "Connecting to Home Assistant...");
        Poll();
    }

    void EditSettings()
    {
        if (settings != null) { settings.Activate(); return; }
        using (settings = new SettingsForm(profile, autonomy, false))
        {
            if (settings.ShowDialog() == DialogResult.OK)
            {
                autonomy = settings.Plan;
                Connect(settings.Result);
            }
        }
        settings = null;
    }

    void ShowAdvice()
    {
        if (adviceForm == null)
        {
            adviceForm = new AdviceForm(advice, EditSettings);
            adviceForm.FormClosed += delegate { adviceForm = null; };
            adviceForm.Show();
        }
        adviceForm.Activate();
    }

    void SetAdvice(Advice next)
    {
        advice = next;
        adviceItem.Text = next.Menu;
        if (adviceForm != null) adviceForm.Display(next);
        if (grid != "") tray.Text = Fit(Advice.Tooltip(baseTip, next.Hint));
    }

    void ClearAdvice()
    {
        grid = "";
        SetAdvice(Advice.Empty("No current inverter data."));
    }

    // A separate request keeps the six-field reading and the icon independent of the optional sensors.
    async Task UpdateAdvice(HttpClient client)
    {
        if (grid == "") return;
        if (autonomy.Target == "" && (autonomy.Schedule == "" || grid == "on"))
        {
            SetAdvice(Advice.Empty(autonomy.Schedule == "" ? "No target time is set. Enter a time or a helper in Settings."
                : "No fixed target time is set. The outage schedule is used only while the grid is off."));
            return;
        }
        if (DateTime.UtcNow < nextAdvice) return;
        Advice next;
        try
        {
            using (var body = new StringContent(autonomy.Query(profile), Encoding.UTF8, "application/json"))
            using (var limit = new CancellationTokenSource(1500)) // Do not hold up the next icon update.
            using (var resp = await client.PostAsync(profile.Server + "/api/template", body, limit.Token))
            {
                resp.EnsureSuccessStatusCode();
                next = Advice.Evaluate(await resp.Content.ReadAsStringAsync(), grid == "on");
            }
        }
        catch (Exception) { next = Advice.Empty("Could not read the target time and loads from Home Assistant."); }
        if (client != http) return;
        // Without a target or an answer there is no reason to ask every ten seconds.
        if (!next.HasTarget) nextAdvice = DateTime.UtcNow.AddMinutes(1);
        SetAdvice(next);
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
                    failures.Reset();
                    ClearAdvice();
                    Show(IconPainter.Grey, "?", "Home Assistant rejected the token\nRight-click -> Settings");
                    return;
                }
                resp.EnsureSuccessStatusCode();
                Apply(text);
                failures.Reset();
            }
            await UpdateAdvice(client);
        }
        catch (Exception)
        {
            if (client != http) return;
            // One missed poll is tolerated; after two, never keep showing a stale colour.
            DateTime? since = failures.Record(DateTime.Now);
            if (since.HasValue)
            {
                ClearAdvice();
                Show(IconPainter.Grey, "?", "Home Assistant unreachable\nsince " + since.Value.ToString("HH:mm", CultureInfo.InvariantCulture));
            }
        }
        finally { if (client == http) busy = false; }
    }

    static double? Num(string s)
    {
        double v;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v)) return v;
        return null;
    }

    internal static string Dur(double minutes)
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
        string title = grid == "on" ? "Grid on" : "GRID OFF";
        string detail = " · " + pct + "%";
        if (grid == "off")
        {
            if (runtimeH != null) detail += "\n" + RuntimeForecast(utcNow, runtimeH.Value);
        }
        else
        {
            if (pct >= 100) detail += " (full)";
            if (pct < 100 && toFullMin > 0 && (battW == null || battW < 0))
            {
                string charging = battW.HasValue ? "Charging " + (-battW.Value / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " kW · full in " : "Full in ";
                string duration = Dur(toFullMin.Value);
                if (title.Length + detail.Length + 1 + charging.Length + duration.Length > 63) charging = "Full in ";
                detail += "\n" + charging + duration;
            }
            else if (runtimeH != null) detail += "\nBackup ≈ " + Dur(runtimeH.Value * 60);
        }
        // Drop optional status text before it pushes the charge or forecast out of the tooltip.
        if (title.Length + since.Length + detail.Length > 63 || since.IndexOfAny(new char[] { '\r', '\n' }) >= 0)
            since = "";
        return title + since + detail;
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

    static int DisplayCharge(double charge)
    {
        // Reserve the full indicator for an actual 100% reading.
        return charge == 100 ? 100 : Math.Min(99, (int)Math.Round(charge));
    }

    void Apply(string text)
    {
        string[] p = text.Trim().Split('|');
        string state = p.Length > 0 ? p[0].Trim() : "";
        double? soc = p.Length > 1 ? Num(p[1]) : null;

        if (soc == null || soc < 0 || soc > 100 || (state != "on" && state != "off"))
        {
            nextAdvice = DateTime.MinValue;
            ClearAdvice();
            Show(IconPainter.Grey, "?", "Inverter data unavailable");
            return;
        }

        int pct = DisplayCharge(soc.Value);
        string label = pct.ToString(CultureInfo.InvariantCulture);
        if (state != grid && autonomy.Schedule != "") nextAdvice = DateTime.MinValue; // A new outage may have a scheduled end.
        grid = state;
        baseTip = FormatTip(p, grid, pct, DateTime.UtcNow);
        Show(grid == "on" ? IconPainter.Green : IconPainter.Red, label, Advice.Tooltip(baseTip, advice.Hint));
        string message = alerts.Observe(grid, soc.Value);
        if (message != "")
            tray.ShowBalloonTip(8000, "BatteryTray", message,
                grid == "off" || soc.Value <= alerts.Threshold ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    static string Fit(string tip)
    {
        return tip.Length > 63 ? tip.Substring(0, 63) : tip; // NotifyIcon.Text limit on .NET Framework
    }

    void Show(Color bg, string label, string tip)
    {
        tray.Text = Fit(tip);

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
        if (adviceForm != null) adviceForm.Close();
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

        if (args.Length == 2 && (args[0] == "--settings-preview" || args[0] == "--autonomy-preview"))
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var demo = new Profile { Server = "https://home.example.org", Dashboard = "/energy" };
            var plan = new Autonomy { Schedule = "sensor.outages_electricity", House = "sensor.house_power", Energy = "sensor.battery_usable_energy",
                Loads = new string[] { "sensor.water_heater_power", "sensor.dehumidifier_power" } };
            using (Form form = args[0] == "--settings-preview" ? (Form)new SettingsForm(demo, plan, true)
                : new AdviceForm(Advice.Sample(), delegate { }))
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
