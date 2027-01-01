using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

public sealed class Release
{
    public class Asset
    {
        public string name { get; set; }
        public string digest { get; set; }
    }
    public string tag_name { get; set; }
    public bool? draft { get; set; }
    public bool? prerelease { get; set; }
    public Asset[] assets { get; set; }
}

static class Updates
{
    const string Repository = "artemiuss/ha-battery-tray";
    const string Binary = "BatteryTray.exe";
    static readonly string Preference = Path.Combine(Profile.Folder, "automatic-updates");
    static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version;

    public static bool Enabled { get { return File.Exists(Preference); } }

    public static void Set(bool enabled)
    {
        Directory.CreateDirectory(Profile.Folder);
        if (enabled) File.WriteAllText(Preference, "enabled");
        else File.Delete(Preference);
    }

    public static Version VersionOf(string tag)
    {
        if (!Regex.IsMatch(tag ?? "", @"^v(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z"))
            throw new InvalidDataException("Invalid release version.");
        return new Version(tag.Substring(1) + ".0");
    }

    public static Release Parse(string json)
    {
        var release = new JavaScriptSerializer().Deserialize<Release>(json);
        if (release == null || release.draft != false || release.prerelease != false || release.assets == null)
            throw new InvalidDataException("Expected a stable release.");
        VersionOf(release.tag_name);
        return release;
    }

    static string Digest(Release release, string name)
    {
        var assets = Array.FindAll(release.assets, a => a.name == name);
        if (assets.Length != 1 || !Regex.IsMatch(assets[0].digest ?? "", @"^sha256:[0-9a-f]{64}\z"))
            throw new InvalidDataException("Missing release digest.");
        return assets[0].digest.Substring(7);
    }

    public static string Hash(byte[] bytes)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    public static void Verify(Release release, byte[] bytes, byte[] checksums)
    {
        string digest = Digest(release, Binary);
        if (Hash(bytes) != digest || Hash(checksums) != Digest(release, "SHA256SUMS.txt"))
            throw new InvalidDataException("Release digest mismatch.");
        string[] matches = Array.FindAll(Encoding.ASCII.GetString(checksums).Split('\n'),
            line => line.TrimEnd('\r').EndsWith("BatteryTray.exe", StringComparison.Ordinal));
        if (matches.Length != 1 || matches[0].TrimEnd('\r') != digest + " *BatteryTray.exe")
            throw new InvalidDataException("Invalid release checksums.");
    }

    public static bool Trusted(Uri uri)
    {
        return uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo == "" &&
            (uri.Host == "api.github.com" || uri.Host == "github.com" ||
             uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com");
    }

    // Never reuse Home Assistant's authenticated client for GitHub.
    static async Task<byte[]> Download(HttpClient client, string url)
    {
        Uri uri = new Uri(url);
        for (int hop = 0; hop < 4 && Trusted(uri); hop++)
        {
            using (var response = await client.GetAsync(uri))
            {
                if (response.IsSuccessStatusCode) return await response.Content.ReadAsByteArrayAsync();
                int code = (int)response.StatusCode;
                if (code < 300 || code >= 400 || response.Headers.Location == null)
                    throw new HttpRequestException("Release download failed.");
                uri = new Uri(uri, response.Headers.Location);
            }
        }
        throw new InvalidDataException("Unexpected redirect.");
    }

    public static async Task<Release> Latest(HttpClient client)
    {
        byte[] data = await Download(client, "https://api.github.com/repos/" + Repository + "/releases/latest");
        return Parse(Encoding.UTF8.GetString(data));
    }

    static HttpClientHandler CreateHandler()
    {
        // The standalone Framework build defaults to SSL 3.0 and TLS 1.0.
        // Limit this override to GitHub without changing Home Assistant connections.
        return new HttpClientHandler {
            AllowAutoRedirect = false,
            UseCookies = false,
            SslProtocols = System.Security.Authentication.SslProtocols.Tls12
        };
    }

    public static HttpClient Client()
    {
        var client = new HttpClient(CreateHandler());
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BatteryTray/" + Current);
        client.Timeout = TimeSpan.FromSeconds(25);
        client.MaxResponseContentBufferSize = 8388608;
        return client;
    }

    public static async Task<byte[]> Fetch(HttpClient client, Release release)
    {
        VersionOf(release.tag_name);
        string root = "https://github.com/" + Repository + "/releases/download/" + release.tag_name + "/";
        byte[] checksums = await Download(client, root + "SHA256SUMS.txt");
        byte[] bytes = await Download(client, root + Binary);
        Verify(release, bytes, checksums);
        return bytes;
    }

    // Keep the previous file alongside the app. If replacement fails, restore it.
    public static string Replace(string path, byte[] bytes, Version version)
    {
        string suffix = Guid.NewGuid().ToString("N");
        string staged = path + "." + suffix + ".tmp";
        string previous = path + "." + suffix + ".bak";
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(bytes, 0, bytes.Length);
            if (Hash(File.ReadAllBytes(staged)) != Hash(bytes) ||
                AssemblyName.GetAssemblyName(staged).Version != version)
                throw new InvalidDataException("Executable version mismatch.");
            File.Move(path, previous);
            try { File.Move(staged, path); }
            catch { File.Move(previous, path); throw; }
            return previous;
        }
        finally { if (File.Exists(staged)) File.Delete(staged); }
    }

    public static async Task<bool> Run(bool automatic, Func<bool> canRestart)
    {
        using (var client = Client())
        {
            Release release = await Latest(client);
            Version next = VersionOf(release.tag_name);
            if (next <= Current)
            {
                if (!automatic) MessageBox.Show("BatteryTray is up to date.", "BatteryTray");
                return false;
            }
            if (!canRestart()) return false;
            if (!automatic && MessageBox.Show("Install " + release.tag_name + " from GitHub and restart? " +
                "The build is unsigned. Your settings and a backup of the executable will be kept.",
                "BatteryTray", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return false;
            byte[] bytes = await Fetch(client, release);
            if (!canRestart() || (automatic && !Enabled)) return false;
            string path = Application.ExecutablePath;
            string previous = Replace(path, bytes, next);
            try
            {
                using (var process = Process.Start(new ProcessStartInfo(path, "--updated") { UseShellExecute = false }))
                    if (process == null) throw new IOException("Failed to start BatteryTray.");
            }
            catch
            {
                File.Move(path, path + "." + Guid.NewGuid().ToString("N") + ".failed");
                File.Move(previous, path);
                throw;
            }
            return true;
        }
    }
}
