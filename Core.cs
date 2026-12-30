using System.IO;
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
    public string Language { get; set; } = "";
    public bool ScreenshotsEnabled { get; set; } = true;
    public string ScreenshotKey { get; set; } = "Ctrl+Alt+S";
    public bool CopyScreenshot { get; set; } = true;
    /// <summary>What is copied after a screenshot: "photo" or "pdf" (when CopyScreenshot is on).</summary>
    public string CopyAs { get; set; } = "photo";
    /// <summary>What is saved after a screenshot: "photo", "pdf" or "both".</summary>
    public string SaveAs { get; set; } = "photo";
    /// <summary>Copy each PDF that lands in the Downloads folder to the clipboard.</summary>
    public bool CopyDownloadedPdfs { get; set; } = true;
    /// <summary>Settings sections that are docked (closed). Empty means all are open.</summary>
    public List<string> DockedSections { get; set; } = new();
    public bool KeepInTray { get; set; } = true;
    public bool TrayHinted { get; set; }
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
    public static List<ShotEntry> LoadShots() => Load<List<ShotEntry>>("screenshots.json");
    public static void SaveShots(List<ShotEntry> s) => Save("screenshots.json", s);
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

/// <summary>A page picture. The page size is in PDF points; zero means the pixels are treated as 96 DPI.</summary>
public record JpegPage(byte[] Data, int Width, int Height, double PageWidth = 0, double PageHeight = 0);

public static class PdfWriter
{
    public static void Write(string dest, IReadOnlyList<JpegPage> pages)
    {
        DownloadWatcher.WroteOurselves(dest);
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
            // PDF units are 72 per inch.
            string w = N(p.PageWidth > 0 ? p.PageWidth : p.Width * 0.75), h = N(p.PageHeight > 0 ? p.PageHeight : p.Height * 0.75);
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
