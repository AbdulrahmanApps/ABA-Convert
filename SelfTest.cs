using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ABAConvert;

/// <summary>Run with --selftest FOLDER. Used by the build to test conversions and take screenshots.</summary>
static class SelfTest
{
    public static async Task<int> RunAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        int failures = 0;
        var work = Path.Combine(dir, "work-" + Guid.NewGuid().ToString("N"));
        var shots = Path.Combine(dir, "screenshots");
        Directory.CreateDirectory(work); Directory.CreateDirectory(shots);
        Environment.SetEnvironmentVariable("ABA_DATA_DIR", Path.Combine(work, "data"));

        async Task Test(string name, Func<Task> body)
        {
            try { await body(); log.AppendLine("PASS " + name); }
            catch (Exception e) { failures++; log.AppendLine($"FAIL {name}: {e}"); }
        }
        static void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }

        var png = Path.Combine(work, "Sample photo.png");
        var txt = Path.Combine(work, "Notes.txt");
        var none = new Resize();
        var token = CancellationToken.None;
        await Test("create samples", () =>
        {
            const int w = 600, h = 400;
            var p = new byte[w * h * 4];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            { int i = (y * w + x) * 4; p[i] = 245; p[i + 1] = (byte)(x * 255 / w); p[i + 2] = (byte)(y * 255 / h); p[i + 3] = 255; }
            Engine.SaveImage(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, p, w * 4), png, new ConvertOptions("PNG", 90, none));
            File.WriteAllText(txt, string.Join("\n", Enumerable.Range(1, 120).Select(i => $"Line {i}: ABA Convert text test. مرحبا")));
            return Task.CompletedTask;
        });

        foreach (var f in Engine.AllFormats)
            await Test("image to " + f, async () =>
            {
                var made = await Engine.ConvertAsync(new(png, FileKind.Image, new()), Path.Combine(work, "out." + f.ToLowerInvariant()), new(f, 90, none), token);
                Check(made.Count == 1 && new FileInfo(made[0]).Length > 0, "no output");
                Check(Engine.Detect(made[0]) == (f == "PDF" ? FileKind.Pdf : FileKind.Image), "output not readable");
            });

        await Test("never overwrites", async () =>
        {
            var again = await Engine.ConvertAsync(new(png, FileKind.Image, new()), Path.Combine(work, "out.png"), new("PNG", 90, none), token);
            Check(again[0].EndsWith("out (2).png"), again[0]);
        });

        await Test("edit and resize", async () =>
        {
            var edit = new ImageEdit().CropVisible(new Rect(0, 0, 0.5, 1)).RotateBy(1) with { Gray = true };
            var made = await Engine.ConvertAsync(new(png, FileKind.Image, edit), Path.Combine(work, "edited.png"), new("PNG", 90, new Resize(Percent: 50)), token);
            var img = Engine.Load(made[0]);
            Check(img.PixelWidth == 200 && img.PixelHeight == 150, $"size {img.PixelWidth}x{img.PixelHeight}");
        });

        await Test("combine PDF then PDF to PNG", async () =>
        {
            var items = new List<ConvertItem> { new(png, FileKind.Image, new()), new(png, FileKind.Image, new(1)) };
            var pdf = Engine.CombinePdf(items, Path.Combine(work, "both.pdf"), new("PDF", 90, none), token);
            var pages = await Task.Run(() => Engine.ConvertAsync(new(pdf, FileKind.Pdf, new()), Path.Combine(work, "page.png"), new("PNG", 90, none), token));
            Check(pages.Count == 2 && pages.All(File.Exists), $"pages {pages.Count}");
        });

        await Test("text to PDF", async () =>
        {
            var made = await Task.Run(() => Engine.ConvertAsync(new(txt, FileKind.Text, new()), Path.Combine(work, "notes.pdf"), new("PDF", 90, none), token));
            var pages = await Task.Run(() => Engine.ConvertAsync(new(made[0], FileKind.Pdf, new()), Path.Combine(work, "notes.png"), new("PNG", 90, none), token));
            Check(pages.Count >= 2, $"pages {pages.Count}");
        });

        await Test("update version compare", () =>
        {
            Check(Updates.Evaluate("v2.0.9", new Version(2, 0, 3)).Available, "newer not detected");
            Check(!Updates.Evaluate("v2.0.3", new Version(2, 0, 3)).Available, "same version flagged");
            return Task.CompletedTask;
        });

        await Test("reads a GitHub release", () =>
        {
            var json = "{\"tag_name\":\"v9.0.0\",\"assets\":[{\"name\":\"ABA-Convert.exe\",\"browser_download_url\":\"https://example.invalid/a.exe\",\"digest\":\"sha256:AB\"}]}";
            var r = Updates.FromRelease(json, new Version(2, 0, 4));
            Check(r.Available && r.Sha256 == "AB" && r.Url!.EndsWith("a.exe"), r.Message);
            return Task.CompletedTask;
        });

        await Test("update replaces the old exe", async () =>
        {
            var target = Path.Combine(work, "old app.exe");
            File.WriteAllText(target, "old");
            var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var a in new[] { "--apply-update", target, "0" }) start.ArgumentList.Add(a);
            start.Environment["ABA_NO_RESTART"] = "1";
            using var p = System.Diagnostics.Process.Start(start)!;
            await p.WaitForExitAsync(new CancellationTokenSource(60000).Token);
            Check(p.ExitCode == 0 && new FileInfo(target).Length == new FileInfo(Environment.ProcessPath!).Length, "not replaced");
        });

        await Test("screenshots", async () =>
        {
            var main = new MainWindow { Width = 1000, Height = 720, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
            main.Show();
            async Task Shot(FrameworkElement root, string name)
            {
                await root.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(400);
                var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                using var fs = File.Create(Path.Combine(shots, name + ".png")); enc.Save(fs);
            }
            await Shot(main.Root, "1-start");
            main.AddFiles([png, Path.Combine(work, "out.jpg")]);
            await Shot(main.Root, "2-convert");
            Store.SaveSettings(new Settings { UseDefaultFolder = true, DefaultFolder = work });
            var second = new MainWindow { Width = 1000, Height = 720 };
            second.Show();
            second.AddFiles([png]);
            second.ConvertButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            for (int i = 0; i < 100 && Store.LoadHistory().Count == 0; i++) await Task.Delay(100);
            Check(Store.LoadHistory().Count == 1, "default folder conversion did not reach history");
            second.Show("history");
            await Shot(second.Root, "3-history");
            second.Show("settings");
            Check(Credit.IsOn(second.SettingsStack), "credit missing");
            await Shot(second.Root, "4-settings");
            var editor = new EditorWindow(png, new ImageEdit());
            editor.Show();
            await Shot(editor.Root, "5-editor");
            editor.Close(); second.Close(); main.Close();
        });

        log.AppendLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
        File.WriteAllText(Path.Combine(dir, "selftest.log"), log.ToString());
        return failures == 0 ? 0 : 1;
    }
}
