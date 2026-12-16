using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows.Media.Imaging;

namespace ABAConvert;

/// <summary>Loads the parts of .NET that the app needs later, right at the start.
/// The app can stay in the tray for days, and a part that is first needed long after starting can fail to load.
/// Loaded early, they are already in memory.</summary>
static class Preload
{
    static readonly string[] Parts =
    [
        "System.Net.Http", "System.Net.Requests", "System.Net.Primitives", "System.Net.WebClient", "System.Net.Security",
        "System.Diagnostics.Tracing", "System.Diagnostics.Process", "System.Security.Cryptography", "System.Text.Json",
        "System.Collections.Specialized", "System.ComponentModel.TypeConverter", "System.Memory", "System.Threading"
    ];

    public static void Run()
    {
        foreach (var part in Parts)
        {
            try { Assembly.Load(part); }
            catch (Exception e) when (e is IOException or BadImageFormatException or ArgumentException) { }
        }
        try
        {
            var logo = BitmapFrame.Create(new Uri("pack://application:,,,/logo.png"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            logo.Freeze();
            _ = new HttpClient();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }
}
