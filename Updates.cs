using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace ABAConvert;

public record UpdateResult(bool Available, string Message, Version? Latest = null, string? Url = null, string? Sha256 = null);

/// <summary>Checks GitHub releases, downloads the new exe and replaces the running one.</summary>
public static class Updates
{
    const string Repo = "AbdulrahmanApps/ABA-Convert";
    const string Asset = "ABA-Convert.exe";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";

    public static Version Current
    {
        get { var v = typeof(Updates).Assembly.GetName().Version!; return new Version(v.Major, v.Minor, Math.Max(v.Build, 0)); }
    }

    static HttpClient Client(TimeSpan timeout, bool redirect = true)
    {
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = redirect }) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ABA-Apps-Updater");
        return http;
    }

    public static UpdateResult Evaluate(string tag, Version current, string? url = null, string? sha = null)
    {
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest))
            return new(false, $"The latest release has an unexpected version: {tag}");
        return latest > current
            ? new(true, $"Version {latest} is available.", latest, url ?? $"https://github.com/{Repo}/releases/download/{tag}/{Asset}", sha)
            : new(false, "You have the latest version.", latest);
    }

    public static UpdateResult FromRelease(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (a.GetProperty("name").GetString() != Asset) continue;
            string? sha = a.TryGetProperty("digest", out var d) && d.GetString() is string s && s.StartsWith("sha256:") ? s[7..] : null;
            return Evaluate(tag, current, a.GetProperty("browser_download_url").GetString(), sha);
        }
        return new(false, "The latest release is still being prepared. Try again in a few minutes.");
    }

    public static async Task<UpdateResult> CheckAsync(Version? current = null)
    {
        current ??= Current;
        try
        {
            using var http = Client(TimeSpan.FromSeconds(20));
            using var response = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            if (response.IsSuccessStatusCode) return FromRelease(await response.Content.ReadAsStringAsync(), current);
            if (response.StatusCode == HttpStatusCode.NotFound) return new(false, "No published release was found on GitHub.");
            // The GitHub API limits anonymous requests, so fall back to the normal releases page.
            using var plain = Client(TimeSpan.FromSeconds(20), false);
            using var page = await plain.GetAsync(ReleasesPage);
            var location = page.Headers.Location?.ToString();
            if (location != null && location.Contains("/releases/tag/"))
                return Evaluate(location[(location.LastIndexOf('/') + 1)..], current);
            return new(false, $"GitHub answered with error {(int)response.StatusCode}. Try again later.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new(false, "Couldn't reach GitHub. Check your internet connection and try again.");
        }
    }

    /// <summary>Downloads the new exe to the temp folder and checks that it arrived complete.</summary>
    public static async Task<string> DownloadAsync(UpdateResult update, IProgress<double>? progress = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ABA Updates", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Asset);
        using var http = Client(TimeSpan.FromMinutes(15));
        using var response = await http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? 0, done = 0;
        await using (var input = await response.Content.ReadAsStreamAsync())
        await using (var output = File.Create(file))
        {
            var buffer = new byte[81920];
            using var stall = new CancellationTokenSource();
            while (true)
            {
                stall.CancelAfter(TimeSpan.FromSeconds(60));
                int n = await input.ReadAsync(buffer, stall.Token);
                if (n == 0) break;
                await output.WriteAsync(buffer.AsMemory(0, n));
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        bool ok = done > 2 && (total == 0 || done == total);
        if (ok)
        {
            await using var check = File.OpenRead(file);
            ok = check.ReadByte() == 'M' && check.ReadByte() == 'Z';
            check.Position = 0;
            if (ok && update.Sha256 != null)
                ok = Convert.ToHexString(await SHA256.HashDataAsync(check)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        if (!ok) { File.Delete(file); throw new InvalidDataException("The download was damaged."); }
        return file;
    }

    /// <summary>Starts the downloaded exe, which replaces this one after it closes.</summary>
    public static void StartInstall(string downloaded)
    {
        var start = new ProcessStartInfo(downloaded) { UseShellExecute = false };
        start.ArgumentList.Add("--apply-update");
        start.ArgumentList.Add(Environment.ProcessPath!);
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(start);
    }

    /// <summary>Runs inside the downloaded exe: --apply-update TARGET OLDPID.</summary>
    public static async Task<int> ApplyAsync(string target, int oldPid)
    {
        bool quiet = Environment.GetEnvironmentVariable("ABA_NO_RESTART") == "1";
        try
        {
            if (oldPid > 0) { using var old = Process.GetProcessById(oldPid); old.WaitForExit(30000); }
        }
        catch (ArgumentException) { }
        Exception? error = null;
        for (int i = 0; i < 30; i++)
        {
            try { File.Copy(Environment.ProcessPath!, target, true); error = null; break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e; await Task.Delay(500); }
        }
        if (error != null)
        {
            if (!quiet) MessageBox.Show($"Couldn't replace the app:\n{error.Message}\n\nClose all copies of the app and try again, or replace it with this file:\n{Environment.ProcessPath}", "Update", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
        if (!quiet) Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        return 0;
    }

    /// <summary>Used by the build after publishing: checks and downloads the real release.</summary>
    public static async Task<int> LiveTestAsync(string report)
    {
        try
        {
            var result = await CheckAsync(new Version(0, 0, 0));
            if (!result.Available) throw new InvalidOperationException(result.Message);
            var file = await DownloadAsync(result);
            File.WriteAllText(report, $"PASS downloaded {result.Latest}, {new FileInfo(file).Length} bytes, checksum {(result.Sha256 == null ? "not provided" : "matched")}");
            return 0;
        }
        catch (Exception e) { File.WriteAllText(report, "FAIL " + e.Message); return 1; }
    }
}
