using System.IO;
using System.Windows;

namespace ABAConvert;

public partial class App : Application
{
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
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "ABA Convert", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        var saved = Store.LoadSettings();
        Lang.Use(saved.Language.Length > 0 ? saved.Language : Lang.DefaultFor(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName));
        MainWindow = new MainWindow();
        MainWindow.Show();
        var files = e.Args.Where(File.Exists).ToArray();
        if (files.Length > 0) ((MainWindow)MainWindow).AddFiles(files);
    }
}
