using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace ABAConvert;

public class Settings
{
    public bool UseDefaultFolder { get; set; }
    public string DefaultFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ABA Convert");
    public bool OpenFolderAfter { get; set; }
    public double Quality { get; set; } = 90;
    public string LastFormat { get; set; } = "PNG";
    public List<string> HiddenFormats { get; set; } = new();
}

public class HistoryEntry
{
    public string Source { get; set; } = "";
    public string Output { get; set; } = "";
    public string Format { get; set; } = "";
    public DateTime When { get; set; }
}

public static class Store
{
    public static string Folder => Environment.GetEnvironmentVariable("ABA_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ABA Convert");

    static T Load<T>(string name) where T : new()
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Folder, name))) ?? new T(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new T(); }
    }

    static void Save<T>(string name, T value)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, name);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
        File.Move(path + ".tmp", path, true);
    }

    public static Settings LoadSettings() => Load<Settings>("settings.json");
    public static void SaveSettings(Settings s) => Save("settings.json", s);
    public static List<HistoryEntry> LoadHistory() => Load<List<HistoryEntry>>("history.json");
    public static void SaveHistory(List<HistoryEntry> h) => Save("history.json", h);
}

public static class Paths
{
    /// <summary>Returns a path that does not exist yet, adding " (2)", " (3)"... when needed.</summary>
    public static string Unique(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var next = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(next) && !Directory.Exists(next)) return next;
        }
    }
}

public record JpegPage(byte[] Data, int Width, int Height);

public static class PdfWriter
{
    public static void Write(string dest, IReadOnlyList<JpegPage> pages)
    {
        using var fs = new FileStream(dest, FileMode.CreateNew);
        var offsets = new List<long>();
        void W(string s) => fs.Write(Encoding.ASCII.GetBytes(s));
        void Begin(int id) { offsets.Add(fs.Position); W($"{id} 0 obj\n"); }
        string N(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        W("%PDF-1.4\n");
        Begin(1); W("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        var kids = string.Join(" ", Enumerable.Range(0, pages.Count).Select(i => $"{3 + i * 3} 0 R"));
        Begin(2); W($"<< /Type /Pages /Kids [{kids}] /Count {pages.Count} >>\nendobj\n");
        for (int i = 0; i < pages.Count; i++)
        {
            var p = pages[i];
            int page = 3 + i * 3, image = page + 1, content = page + 2;
            // Pixels are treated as 96 DPI; PDF units are 72 per inch.
            string w = N(p.Width * 0.75), h = N(p.Height * 0.75);
            Begin(page); W($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>\nendobj\n");
            Begin(image); W($"<< /Type /XObject /Subtype /Image /Width {p.Width} /Height {p.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {p.Data.Length} >>\nstream\n");
            fs.Write(p.Data); W("\nendstream\nendobj\n");
            var cmd = $"q {w} 0 0 {h} 0 0 cm /Im0 Do Q\n";
            Begin(content); W($"<< /Length {cmd.Length} >>\nstream\n{cmd}endstream\nendobj\n");
        }
        long xref = fs.Position;
        W($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
}

public record UpdateResult(bool Available, string Message, string? Url);

public static class Updates
{
    public const string ReleasesPage = "https://github.com/AbdulrahmanApps/ABA-Convert/releases/latest";
    const string Api = "https://api.github.com/repos/AbdulrahmanApps/ABA-Convert/releases/latest";

    public static Version Current
    {
        get { var v = typeof(Updates).Assembly.GetName().Version!; return new Version(v.Major, v.Minor, Math.Max(v.Build, 0)); }
    }

    public static UpdateResult Compare(string tag, Version current)
    {
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest))
            return new(false, $"The latest release has an unexpected version: {tag}", ReleasesPage);
        return latest > current
            ? new(true, $"Version {latest} is available.", ReleasesPage)
            : new(false, "You have the latest version.", null);
    }

    public static async Task<UpdateResult> CheckAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ABA-Convert");
            using var response = await http.GetAsync(Api);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new(false, "No public release was found. The download page may require signing in to GitHub.", ReleasesPage);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return Compare(json.RootElement.GetProperty("tag_name").GetString() ?? "", Current);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            return new(false, "Couldn't check for updates. Check your internet connection and try again.", null);
        }
    }
}
