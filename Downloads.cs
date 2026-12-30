using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;

namespace ABAConvert;

/// <summary>Watches a folder and its subfolders and reports each new PDF once it has been completely downloaded or saved. Nothing is read beyond its first bytes.</summary>
public sealed class DownloadWatcher : IDisposable
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern string SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token);

    /// <summary>Screenshot PDFs. What is copied for a screenshot is decided by the screenshot settings, not by this.</summary>
    static readonly ConcurrentDictionary<string, DateTime> Own = new(StringComparer.OrdinalIgnoreCase);
    public static void WroteOurselves(string path) => Own[Path.GetFullPath(path)] = DateTime.UtcNow;

    /// <summary>The person's Downloads folder, wherever they moved it.</summary>
    public static string DefaultFolder()
    {
        try { return SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero); }
        catch (Exception e) when (e is COMException or FileNotFoundException or DirectoryNotFoundException)
        { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"); }
    }

    /// <summary>Where new PDFs are looked for: Downloads, Desktop, Documents and the app's save folder, without folders already inside another.</summary>
    public static List<string> Folders(string saveFolder) => Roots([DefaultFolder(),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), saveFolder]);

    public static List<string> Roots(IEnumerable<string> folders)
    {
        var roots = new List<string>();
        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f))
                     .Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).OrderBy(f => f.Length))
            if (!roots.Any(r => folder.Equals(r, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(Path.TrimEndingDirectorySeparator(r) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                roots.Add(folder);
        return roots;
    }

    readonly FileSystemWatcher watcher;
    readonly Action<string> found;
    readonly ConcurrentDictionary<string, bool> waiting = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, (long Length, DateTime Written)> done = new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationTokenSource stop = new();

    /// <param name="found">Called on a background thread with the full path of a finished PDF.</param>
    public DownloadWatcher(string folder, Action<string> found)
    {
        this.found = found;
        watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName, InternalBufferSize = 64 * 1024, IncludeSubdirectories = true };
        // Browsers and editors often save under a temporary name and rename when done, so renames count too.
        watcher.Created += (_, e) => Consider(e.FullPath);
        watcher.Renamed += (_, e) => Consider(e.FullPath);
        watcher.EnableRaisingEvents = true;
    }

    void Consider(string path)
    {
        if (!path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal)) return;
        if (Own.TryGetValue(path, out var when) && DateTime.UtcNow - when < TimeSpan.FromMinutes(1)) return;
        if (!waiting.TryAdd(path, true)) return;
        _ = WaitUntilFinished(path);
    }

    async Task WaitUntilFinished(string path)
    {
        try
        {
            long last = -1;
            // Up to 30 minutes, for slow downloads that are written straight under their final name.
            for (int i = 0; i < 2400 && !stop.IsCancellationRequested; i++)
            {
                await Task.Delay(750, stop.Token);
                var info = new FileInfo(path);
                if (!info.Exists) return;
                // A file that is only in the cloud (OneDrive) is left alone: reading it would download it.
                if (((int)info.Attributes & (0x1000 | 0x40000 | 0x400000)) != 0) return;
                if (info.Length > 0 && info.Length == last && IsPdf(path))
                {
                    var stamp = (info.Length, info.LastWriteTimeUtc);
                    if (done.TryGetValue(path, out var seen) && seen == stamp) return;
                    done[path] = stamp;
                    found(path);
                    return;
                }
                last = info.Length;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { }
        finally { waiting.TryRemove(path, out _); }
    }

    /// <summary>True when nothing is still writing the file and it starts like a PDF.</summary>
    static bool IsPdf(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> head = stackalloc byte[5];
            return file.ReadAtLeast(head, 5, false) == 5 && head.SequenceEqual("%PDF-"u8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        stop.Cancel();
        watcher.Dispose();
    }
}
