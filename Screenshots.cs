using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ABAConvert;

public class ShotEntry
{
    public string Image { get; set; } = "";
    public string Pdf { get; set; } = "";
    public DateTime When { get; set; }
}

/// <summary>Copies the screen into a picture. Nothing is kept anywhere except what the person chooses to save.</summary>
public static class Capture
{
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int sx, int sy, int operation);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    /// <summary>All screens together, in pixels.</summary>
    public static Int32Rect VirtualScreen => new(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    public static BitmapSource Screen()
    {
        var area = VirtualScreen;
        if (area.Width <= 0 || area.Height <= 0) throw new InvalidOperationException("No screen was found.");
        var screen = GetDC(IntPtr.Zero);
        var dc = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, area.Width, area.Height);
        var old = SelectObject(dc, bitmap);
        try
        {
            // SRCCOPY plus CAPTUREBLT, so that windows drawn in layers are included.
            if (!BitBlt(dc, 0, 0, area.Width, area.Height, screen, area.X, area.Y, 0x00CC0020 | 0x40000000))
                throw new InvalidOperationException("Windows would not copy the screen.");
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var plain = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
            int stride = area.Width * 4;
            var pixels = new byte[stride * area.Height];
            plain.CopyPixels(pixels, stride, 0);
            var result = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
            result.Freeze();
            return result;
        }
        finally { SelectObject(dc, old); DeleteObject(bitmap); DeleteDC(dc); ReleaseDC(IntPtr.Zero, screen); }
    }
}

/// <summary>A key combination such as Ctrl+Alt+S.</summary>
public sealed record Hotkey(bool Ctrl, bool Alt, bool Shift, bool Win, Key Key)
{
    public static Hotkey Default => new(true, true, false, false, Key.S);

    public uint Modifiers => (Alt ? 1u : 0) | (Ctrl ? 2u : 0) | (Shift ? 4u : 0) | (Win ? 8u : 0);
    public uint Vk => (uint)KeyInterop.VirtualKeyFromKey(Key);

    /// <summary>A bare letter would stop that letter from working everywhere, so only function keys and Print Screen may stand alone.</summary>
    public bool IsValid => Key != Key.None && (Modifiers != 0 || Key is (>= Key.F1 and <= Key.F24) or Key.Snapshot);

    public string Text
    {
        get
        {
            var parts = new List<string>();
            if (Ctrl) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            if (Win) parts.Add("Win");
            parts.Add(Key == Key.Snapshot ? "PrintScreen" : Key is >= Key.D0 and <= Key.D9 ? ((int)Key - (int)Key.D0).ToString() : Key.ToString());
            return string.Join("+", parts);
        }
    }

    public static Hotkey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        bool ctrl = false, alt = false, shift = false, win = false;
        foreach (var p in parts[..^1])
        {
            switch (p.ToLowerInvariant())
            {
                case "ctrl": ctrl = true; break;
                case "alt": alt = true; break;
                case "shift": shift = true; break;
                case "win": win = true; break;
                default: return null;
            }
        }
        var name = parts[^1];
        Key key;
        if (name.Equals("PrintScreen", StringComparison.OrdinalIgnoreCase)) key = Key.Snapshot;
        else if (name.Length == 1 && char.IsDigit(name[0])) key = Key.D0 + (name[0] - '0');
        else if (name.All(char.IsDigit) || !Enum.TryParse(name, true, out key)) return null;
        var result = new Hotkey(ctrl, alt, shift, win, key);
        return result.IsValid && !IsModifier(key) ? result : null;
    }

    public static bool IsModifier(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System or Key.None;
}

/// <summary>Listens for one key combination for the whole computer, through Windows' own hotkey feature.</summary>
public sealed class HotkeyHost : IDisposable
{
    const int Id = 0x5353, WmHotkey = 0x0312;
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);

    readonly HwndSource source;
    bool registered;
    public event Action? Pressed;

    public HotkeyHost(Window window)
    {
        source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle())!;
        source.AddHook(Hook);
    }

    IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotkey && wParam.ToInt32() == Id) { handled = true; Pressed?.Invoke(); }
        return IntPtr.Zero;
    }

    /// <summary>Returns false when another program already uses the combination.</summary>
    public bool Register(Hotkey? key)
    {
        Unregister();
        if (key == null) return true;
        // 0x4000 stops the shot from repeating while the key is held.
        registered = RegisterHotKey(source.Handle, Id, key.Modifiers | 0x4000, key.Vk);
        return registered;
    }

    public void Unregister()
    {
        if (registered) UnregisterHotKey(source.Handle, Id);
        registered = false;
    }

    public void Dispose() { Unregister(); source.RemoveHook(Hook); }
}

/// <summary>The dimmed copy of the screen where an area is chosen.</summary>
sealed class SelectionWindow : Window
{
    readonly BitmapSource shot;
    readonly Rectangle border = new() { Stroke = Brushes.White, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 4, 2 }, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    readonly System.Windows.Shapes.Path dim = new() { Fill = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), IsHitTestVisible = false };
    Point start;
    bool dragging;

    public BitmapSource? Result { get; private set; }

    public SelectionWindow(BitmapSource shot, Int32Rect area, double dpiX, double dpiY)
    {
        this.shot = shot;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
        Background = Brushes.Black; Cursor = Cursors.Cross;
        // Selecting uses plain left-to-right coordinates, even when the app is in Arabic.
        FlowDirection = FlowDirection.LeftToRight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = area.X / dpiX; Top = area.Y / dpiY; Width = area.Width / dpiX; Height = area.Height / dpiY;

        var canvas = new Canvas { Width = Width, Height = Height };
        canvas.Children.Add(new Image { Source = shot, Width = Width, Height = Height, Stretch = Stretch.Fill });
        canvas.Children.Add(dim);
        canvas.Children.Add(border);
        var hint = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(220, 17, 24, 39)), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 9, 16, 9), IsHitTestVisible = false,
            Child = new TextBlock { Text = Lang.T("Drag to select an area. Enter captures the whole screen. Esc cancels."), Foreground = Brushes.White, FontFamily = Lang.Font, FontSize = 14 }
        };
        hint.Loaded += (_, _) => { Canvas.SetLeft(hint, Math.Max(0, (Width - hint.ActualWidth) / 2)); Canvas.SetTop(hint, 24); };
        canvas.Children.Add(hint);
        Content = canvas;
        Shade(Rect.Empty);

        Loaded += (_, _) => { Activate(); Focus(); };
        MouseLeftButtonDown += (_, e) => { start = e.GetPosition(this); dragging = true; CaptureMouse(); };
        MouseMove += (_, e) => { if (dragging) Shade(new Rect(start, e.GetPosition(this))); };
        MouseLeftButtonUp += (_, e) =>
        {
            if (!dragging) return;
            dragging = false; ReleaseMouseCapture();
            var r = new Rect(start, e.GetPosition(this));
            if (r.Width >= 4 && r.Height >= 4) Complete(r); else Shade(Rect.Empty);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key is Key.Enter or Key.Return) { Result = shot; Close(); }
        };
    }

    void Shade(Rect hole)
    {
        Geometry all = new RectangleGeometry(new Rect(0, 0, Width, Height));
        border.Visibility = hole.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        if (hole.IsEmpty) { dim.Data = all; return; }
        Canvas.SetLeft(border, hole.X); Canvas.SetTop(border, hole.Y); border.Width = hole.Width; border.Height = hole.Height;
        dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(hole));
    }

    /// <summary>Takes the chosen area (in window units) out of the screen copy and closes.</summary>
    public void Complete(Rect area)
    {
        double sx = shot.PixelWidth / Width, sy = shot.PixelHeight / Height;
        int x = Math.Clamp((int)Math.Round(area.X * sx), 0, shot.PixelWidth - 1), y = Math.Clamp((int)Math.Round(area.Y * sy), 0, shot.PixelHeight - 1);
        int w = Math.Clamp((int)Math.Round(area.Width * sx), 1, shot.PixelWidth - x), h = Math.Clamp((int)Math.Round(area.Height * sy), 1, shot.PixelHeight - y);
        var crop = new CroppedBitmap(shot, new Int32Rect(x, y, w, h));
        crop.Freeze();
        Result = crop;
        Close();
    }
}

public sealed record ShotResult(ShotEntry Entry, string? CopyPdf);

public static class Screenshots
{
    const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Folder(Settings s) => System.IO.Path.Combine(s.DefaultFolder, "Screenshots");

    /// <summary>Saves the picture as a PNG in the Screenshots folder. A PDF is made later, on request.</summary>
    public static async Task<ShotEntry> SaveAsync(BitmapSource picture, Settings s, DateTime? now = null)
    {
        var folder = Folder(s);
        Directory.CreateDirectory(folder);
        var when = now ?? DateTime.Now;
        var stamp = when.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var image = Paths.Unique(System.IO.Path.Combine(folder, $"SS_{stamp}_image.png"));
        await Task.Run(() => Engine.SaveImage(picture, image, new ConvertOptions("PNG", 100, new Resize())));
        return new ShotEntry { Image = image, Pdf = "", When = when };
    }

    /// <summary>Makes the PDF of a saved screenshot, next to its image, and returns its path.</summary>
    public static Task<string> MakePdfAsync(ShotEntry entry, Settings s) => PdfAsync(entry.Image, System.IO.Path.GetDirectoryName(entry.Image)!, entry.When, s);

    static async Task<string> PdfAsync(string image, string folder, DateTime when, Settings s)
    {
        var stamp = when.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var code = new string(Enumerable.Range(0, 4).Select(_ => Letters[Random.Shared.Next(Letters.Length)]).ToArray());
        var pdf = Paths.Unique(System.IO.Path.Combine(folder, $"SS_{stamp}-{code}_pdf.pdf"));
        var quality = (int)Math.Clamp(s.Quality, 10, 100);
        DownloadWatcher.WroteOurselves(pdf);
        await Task.Run(() => Engine.ConvertAsync(new ConvertItem(image, FileKind.Image, new ImageEdit()), pdf, new ConvertOptions("PDF", quality, new Resize()), CancellationToken.None));
        return pdf;
    }

    /// <summary>Where short-lived files go: a PDF made only to be copied, and the picture of a PDF-only screenshot.</summary>
    public static string TempFolder => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ABA Convert");

    /// <summary>Saves a screenshot the way the settings say (photo, PDF or both) and, when a PDF is to be copied, makes sure that file exists.</summary>
    public static async Task<ShotResult> TakeAsync(BitmapSource picture, Settings s, DateTime? now = null)
    {
        var folder = Folder(s);
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(TempFolder);
        CleanTemp();
        var when = now ?? DateTime.Now;
        var stamp = when.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var save = s.SaveAs is "pdf" or "both" ? s.SaveAs : "photo";
        string image = "", pdf = "", temp = "";
        var source = "";
        try
        {
            if (save != "pdf")
            {
                image = Paths.Unique(System.IO.Path.Combine(folder, $"SS_{stamp}_image.png"));
                await Task.Run(() => Engine.SaveImage(picture, image, new ConvertOptions("PNG", 100, new Resize())));
                source = image;
            }
            else
            {
                // PDF only: the picture is needed just to make the PDF and is removed again.
                temp = System.IO.Path.Combine(TempFolder, $"shot-{Guid.NewGuid():N}.png");
                await Task.Run(() => Engine.SaveImage(picture, temp, new ConvertOptions("PNG", 100, new Resize())));
                source = temp;
            }
            string? copyPdf = null;
            if (save != "photo") { pdf = await PdfAsync(source, folder, when, s); copyPdf = pdf; }
            else if (s.CopyScreenshot && s.CopyAs == "pdf") copyPdf = await PdfAsync(source, TempFolder, when, s);
            return new ShotResult(new ShotEntry { Image = image, Pdf = pdf, When = when }, copyPdf);
        }
        finally { if (temp.Length > 0) { try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } } }
    }

    static void CleanTemp()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(TempFolder))
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1)) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>A small message in the corner of the screen that goes away by itself.</summary>
static class Toast
{
    public static void Show(string title, string hint, Action click)
    {
        bool closed = false;
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = hint, Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
            SizeToContent = SizeToContent.WidthAndHeight, Background = new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27)),
            FlowDirection = Lang.Direction, FontFamily = Lang.Font, WindowStartupLocation = WindowStartupLocation.Manual, Cursor = Cursors.Hand,
            Content = new Border { Padding = new Thickness(18, 12, 18, 12), Child = text }
        };
        window.Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            window.Left = area.Right - window.ActualWidth - 16; window.Top = area.Bottom - window.ActualHeight - 16;
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        void Done() { if (!closed) { closed = true; timer.Stop(); window.Close(); } }
        timer.Tick += (_, _) => Done();
        window.MouseLeftButtonUp += (_, _) => { click(); Done(); };
        window.Closed += (_, _) => { closed = true; timer.Stop(); };
        window.Show();
        timer.Start();
    }
}
