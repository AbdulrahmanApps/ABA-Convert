using System.IO;
using System.Windows;

namespace ABAConvert;

public partial class App : Application
{
    Mutex? single;
    EventWaitHandle? showSignal;
    Tray? tray;
    MainWindow? window;

    static string Pending => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ABA Convert", "pending.txt");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await SelfTest.RunAsync(Path.GetFullPath(e.Args[1])));
            return;
        }
        if (e.Args.Length == 3 && e.Args[0] == "--apply-update")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await Updates.ApplyAsync(e.Args[1], int.TryParse(e.Args[2], out var pid) ? pid : 0));
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--updatecheck")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(await Updates.LiveTestAsync(Path.GetFullPath(e.Args[1])));
            return;
        }
        Preload.Run();
        single = new Mutex(true, @"Local\ABAConvert", out var first);
        showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ABAConvert.Show");
        if (!first && TakeOverFromOldCopy(single)) first = true;
        if (!first)
        {
            // Another copy is already running (maybe in the tray): hand it the files and bring it up.
            var forward = e.Args.Where(File.Exists).Select(Path.GetFullPath).ToArray();
            try
            {
                if (forward.Length > 0) { Directory.CreateDirectory(Path.GetDirectoryName(Pending)!); File.AppendAllLines(Pending, forward); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            showSignal.Set();
            Shutdown();
            return;
        }
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "ABA Convert", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        var saved = Store.LoadSettings();
        Lang.Use(saved.Language.Length > 0 ? saved.Language : Lang.DefaultFor(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName));
        ABAConvert.MainWindow.TrayEnabled = true;
        window = new MainWindow();
        MainWindow = window;
        window.Closed += (_, _) => Shutdown();
        tray = new Tray(Bring, () => window.Quit());
        window.LanguageChanged += () => tray.Retitle();
        window.HiddenToTray += () => tray.Balloon("ABA Convert", Lang.T("Still running in the tray. Click the icon to open it."));
        window.Show();
        var files = e.Args.Where(File.Exists).ToArray();
        if (files.Length > 0) window.AddFiles(files);
        var signal = showSignal;
        new Thread(() => { while (signal.WaitOne()) Dispatcher.BeginInvoke(Bring); }) { IsBackground = true }.Start();
    }

    /// <summary>A copy that started before this exe file was saved is out of date; when its exe was replaced while it ran it can fail
    /// in odd ways. It is closed so that the new exe simply takes over. Returns true when this copy now owns the app.</summary>
    static bool TakeOverFromOldCopy(Mutex single)
    {
        try
        {
            var exe = Environment.ProcessPath!;
            var saved = File.GetLastWriteTimeUtc(exe);
            bool closed = false;
            foreach (var other in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                using (other)
                {
                    if (other.Id == Environment.ProcessId) continue;
                    try
                    {
                        if (other.StartTime.ToUniversalTime() >= saved) continue;
                        other.Kill();
                        other.WaitForExit(3000);
                        closed = true;
                    }
                    catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception) { }
                }
            }
            if (!closed) return false;
            try { return single.WaitOne(3000); }
            catch (AbandonedMutexException) { return true; }   // the closed copy owned it; now this one does
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    void Bring()
    {
        if (window == null) return;
        try
        {
            if (File.Exists(Pending))
            {
                var files = File.ReadAllLines(Pending).Where(File.Exists).ToArray();
                File.Delete(Pending);
                if (files.Length > 0) window.AddFiles(files);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        single?.Dispose();
        base.OnExit(e);
    }
}
