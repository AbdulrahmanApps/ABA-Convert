using System.IO;
using System.Windows;

namespace ABAConvert;

public partial class MainWindow
{
    readonly List<DownloadWatcher> downloads = new();
    readonly List<string> arrived = new();
    DateTime lastArrival;

    /// <summary>Starts or stops watching for new PDFs, as the setting says.</summary>
    void ApplyDownloadWatch()
    {
        StopDownloadWatch();
        if (!settings.CopyDownloadedPdfs) return;
        foreach (var folder in DownloadWatcher.Folders(settings.DefaultFolder))
        {
            try { downloads.Add(new DownloadWatcher(folder, path => Dispatcher.BeginInvoke(() => CopyDownload(path)))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
    }

    void StopDownloadWatch()
    {
        foreach (var watcher in downloads) watcher.Dispose();
        downloads.Clear();
    }

    void DownloadSettingChanged(object sender, RoutedEventArgs e)
    {
        settings.CopyDownloadedPdfs = DownloadCheck.IsChecked == true;
        SaveSettings();
        ApplyDownloadWatch();
    }

    async void CopyDownload(string path)
    {
        if (!settings.CopyDownloadedPdfs || !File.Exists(path)) return;
        // Several downloads arriving together are copied together, so none of them is lost.
        if (DateTime.UtcNow - lastArrival > TimeSpan.FromSeconds(5)) arrived.Clear();
        lastArrival = DateTime.UtcNow;
        arrived.Remove(path);
        arrived.Add(path);
        var files = new System.Collections.Specialized.StringCollection();
        files.AddRange(arrived.Where(File.Exists).ToArray());
        // Another program may be holding the clipboard for a moment.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetFileDropList(files);
                var title = files.Count > 1 ? Lang.F("{0} PDFs copied", files.Count) : Lang.T("PDF copied");
                Toast.Show(title, Path.GetFileName(path), () => Reveal(path));
                return;
            }
            catch (System.Runtime.InteropServices.ExternalException) { await Task.Delay(200); }
        }
    }
}
