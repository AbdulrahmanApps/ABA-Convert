using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Input;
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
        Lang.Use("en");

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

        var docx = Path.Combine(work, "Report.docx");
        await Test("Word document to PDF", async () =>
        {
            WriteSampleDocx(docx, png);
            Check(Engine.Detect(docx) == FileKind.Word, "docx not recognised");
            var made = await Task.Run(() => Engine.ConvertAsync(new(docx, FileKind.Word, new()), Path.Combine(work, "report.pdf"), new("PDF", 90, none), token));
            Check(made.Count == 1 && Engine.Detect(made[0]) == FileKind.Pdf, "no PDF");
        });

        await Test("Word document without Word installed", async () =>
        {
            var pdf = Path.Combine(work, "builtin.pdf");
            await Task.Run(() => Docx.BuiltInAsync(docx, pdf, 90, token));
            var pages = await Task.Run(() => Engine.ConvertAsync(new(pdf, FileKind.Pdf, new()), Path.Combine(work, "builtin.png"), new("PNG", 90, none), token));
            Check(pages.Count == 2, $"pages {pages.Count}");
            var first = Engine.Load(pages[0]);
            File.Copy(pages[0], Path.Combine(shots, "6-word-page.png"), true);
            // A4 stays A4: 595 x 842 points, rendered at twice 96 DPI.
            Check(Math.Abs((double)first.PixelHeight / first.PixelWidth - 842.0 / 595) < 0.01, $"page {first.PixelWidth}x{first.PixelHeight}");
            var bgra = new FormatConvertedBitmap(first, PixelFormats.Bgra32, null, 0);
            var data = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(data, bgra.PixelWidth * 4, 0);
            int dark = 0, coloured = 0;
            for (int i = 0; i < data.Length; i += 4)
            {
                if (data[i] < 80 && data[i + 1] < 80 && data[i + 2] < 80) dark++;
                if (data[i] > 200 && data[i + 1] > 60 && data[i + 1] < 200 && data[i + 2] > 60 && data[i + 2] < 200) coloured++;
            }
            Check(dark > 1000, $"text missing {dark}");
            Check(coloured > 3000, $"picture missing {coloured}");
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

        await Test("Arabic uses the Tajawal font", () =>
        {
            Lang.Use("ar");
            try
            {
                Check(Lang.T("Convert") == "تحويل" && Lang.F("Saving to {0}", "C:\\x") == "الحفظ في C:\\x", "words");
                var typeface = new Typeface(Lang.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                Check(typeface.TryGetGlyphTypeface(out var glyphs), "font not found");
                Check(glyphs!.FamilyNames.Values.Any(n => n.Contains("Tajawal")), "not Tajawal: " + string.Join(",", glyphs.FamilyNames.Values));
                Check(glyphs.CharacterToGlyphMap.ContainsKey('ع'), "no Arabic letters");
                var bold = new Typeface(Lang.Font, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                Check(bold.TryGetGlyphTypeface(out var boldGlyphs) && boldGlyphs!.Weight == FontWeights.Bold, "no bold");
            }
            finally { Lang.Use("en"); }
            return Task.CompletedTask;
        });

        BitmapSource Picture(int w, int h)
        {
            var px = new byte[w * 4 * h];
            for (int i = 0; i < px.Length; i++) px[i] = (byte)(i * 7);
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4);
            bmp.Freeze();
            return bmp;
        }

        await Test("screenshot key text", () =>
        {
            var k = Hotkey.Parse("Ctrl+Alt+S");
            Check(k != null && k.Ctrl && k.Alt && !k.Shift && k.Key == Key.S && k.Text == "Ctrl+Alt+S", "parse");
            Check(Hotkey.Parse("PrintScreen")?.Key == Key.Snapshot && Hotkey.Parse("F9")?.Text == "F9", "single keys");
            Check(Hotkey.Parse("Ctrl+Shift+5")?.Key == Key.D5 && Hotkey.Parse("Ctrl+Shift+5")!.Text == "Ctrl+Shift+5", "digit");
            Check(Hotkey.Parse("S") == null && Hotkey.Parse("Ctrl+") == null && Hotkey.Parse("Foo+S") == null && Hotkey.Parse("") == null && Hotkey.Parse("Ctrl+12") == null, "bad keys accepted");
            Check(Hotkey.Default.Text == "Ctrl+Alt+S" && new Settings().ScreenshotKey == Hotkey.Default.Text, "default");
            return Task.CompletedTask;
        });

        await Test("screenshot key can be registered", () =>
        {
            var window = new Window { Width = 100, Height = 100 };
            window.Show();
            using var host = new HotkeyHost(window);
            Check(host.Register(new Hotkey(true, true, true, false, Key.F12)), "not registered");
            Check(host.Register(null), "not released");
            window.Close();
            return Task.CompletedTask;
        });

        await Test("screenshots are saved as an image, and a PDF is made on request", async () =>
        {
            var settings = new Settings { DefaultFolder = Path.Combine(work, "shots") };
            var entry = await Screenshots.SaveAsync(Picture(300, 200), settings, new DateTime(2026, 12, 6, 10, 30, 15));
            var folder = Path.Combine(settings.DefaultFolder, "Screenshots");
            Check(Path.GetDirectoryName(entry.Image) == folder, "folder");
            Check(Path.GetFileName(entry.Image) == "SS_2026-12-06_10-30-15_image.png", Path.GetFileName(entry.Image));
            Check(entry.Pdf == "" && Directory.GetFiles(folder, "*.pdf").Length == 0, "a PDF was made without being asked");
            entry.Pdf = await Screenshots.MakePdfAsync(entry, settings);
            Check(Path.GetDirectoryName(entry.Pdf) == folder, "pdf folder");
            Check(System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(entry.Pdf), @"^SS_2026-12-06_10-30-15-[A-Z0-9]{4}_pdf\.pdf$"), Path.GetFileName(entry.Pdf));
            Check(File.ReadAllBytes(entry.Pdf).Take(5).SequenceEqual("%PDF-"u8.ToArray()), "not a PDF");
            var back = Engine.Load(entry.Image);
            Check(back.PixelWidth == 300 && back.PixelHeight == 200, "image size");
            Store.SaveShots([entry]);
            Check(Store.LoadShots().Single().Pdf == entry.Pdf, "list not saved");
        });

        await Test("screenshots follow the save and copy choices", async () =>
        {
            Settings Make(string name, string save, bool copy, string copyAs) => new() { DefaultFolder = Path.Combine(work, name), SaveAs = save, CopyScreenshot = copy, CopyAs = copyAs };
            string[] Files(Settings s, string pattern) => Directory.Exists(Screenshots.Folder(s)) ? Directory.GetFiles(Screenshots.Folder(s), pattern) : [];
            bool IsPdf(string path) => File.ReadAllBytes(path).Take(5).SequenceEqual("%PDF-"u8.ToArray());

            var both = Make("save-both", "both", true, "photo");
            var r = await Screenshots.TakeAsync(Picture(120, 90), both, new DateTime(2026, 12, 7, 9, 0, 0));
            Check(File.Exists(r.Entry.Image) && File.Exists(r.Entry.Pdf) && IsPdf(r.Entry.Pdf) && r.CopyPdf == r.Entry.Pdf, "both");

            var pdfOnly = Make("save-pdf", "pdf", false, "photo");
            r = await Screenshots.TakeAsync(Picture(120, 90), pdfOnly, new DateTime(2026, 12, 7, 9, 0, 1));
            Check(r.Entry.Image == "" && File.Exists(r.Entry.Pdf) && IsPdf(r.Entry.Pdf), "pdf only");
            Check(Files(pdfOnly, "*.png").Length == 0 && Files(pdfOnly, "*.pdf").Length == 1, "a picture was left in the folder");
            Check(Directory.GetFiles(Screenshots.TempFolder, "shot-*.png").Length == 0, "temporary picture not removed");

            var photo = Make("save-photo", "photo", true, "photo");
            r = await Screenshots.TakeAsync(Picture(120, 90), photo, new DateTime(2026, 12, 7, 9, 0, 2));
            Check(File.Exists(r.Entry.Image) && r.Entry.Pdf == "" && r.CopyPdf == null && Files(photo, "*.pdf").Length == 0, "photo only");

            var copyPdf = Make("copy-pdf", "photo", true, "pdf");
            r = await Screenshots.TakeAsync(Picture(120, 90), copyPdf, new DateTime(2026, 12, 7, 9, 0, 3));
            Check(r.CopyPdf != null && IsPdf(r.CopyPdf) && !r.CopyPdf.StartsWith(Screenshots.Folder(copyPdf)), "copy as PDF");
            Check(Files(copyPdf, "*.pdf").Length == 0 && Files(copyPdf, "*.png").Length == 1 && r.Entry.Pdf == "", "copy as PDF must not save a PDF");

            var noCopy = Make("copy-off", "photo", false, "pdf");
            r = await Screenshots.TakeAsync(Picture(120, 90), noCopy, new DateTime(2026, 12, 7, 9, 0, 4));
            Check(r.CopyPdf == null, "copy off still made a PDF");

            var round = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(new Settings { CopyAs = "pdf", SaveAs = "both", DockedSections = ["updates"] }))!;
            Check(round.CopyAs == "pdf" && round.SaveAs == "both" && round.DockedSections.SequenceEqual(["updates"]), "settings not kept");
            var fresh = new Settings();
            Check(fresh.CopyAs == "photo" && fresh.SaveAs == "photo" && fresh.DockedSections.Count == 0, "defaults");
        });

        await Test("screenshot editor: crop, highlight, text", () =>
        {
            byte[] At(BitmapSource img, int x, int y)
            {
                var px = new byte[4];
                new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
                return px;
            }
            var white = Enumerable.Repeat((byte)255, 400 * 300 * 4).ToArray();
            var paper = BitmapSource.Create(400, 300, 96, 96, PixelFormats.Bgra32, null, white, 400 * 4);
            var yellow = Color.FromRgb(255, 242, 58);

            var cut = ShotEdits.Render(paper, [new CropEdit(new Int32Rect(10, 20, 200, 100))]);
            Check(cut.PixelWidth == 200 && cut.PixelHeight == 100, "crop size");
            var marked = ShotEdits.Render(paper, [new HighlightEdit(new Int32Rect(50, 50, 100, 40), yellow)]);
            Check(At(marked, 60, 60).SequenceEqual(new byte[] { 58, 242, 255, 255 }) && At(marked, 10, 10).SequenceEqual(new byte[] { 255, 255, 255, 255 }), "highlight");
            var outside = ShotEdits.Render(paper, [new HighlightEdit(new Int32Rect(390, 290, 100, 100), yellow), new CropEdit(new Int32Rect(500, 500, 10, 10))]);
            Check(outside.PixelWidth == 400 && At(outside, 399, 299)[0] == 58, "areas past the edge");

            // Text starts where the person clicked, in both directions.
            foreach (var word in new[] { "Hello", "مرحبا" })
            {
                var written = ShotEdits.Render(paper, [new TextEdit(new Point(120, 100), word, 32, Colors.Black)]);
                var inked = new List<int>();
                for (int x = 0; x < 400; x += 2) for (int y = 100; y < 150; y += 2) if (At(written, x, y)[0] < 128) inked.Add(x);
                Check(inked.Count > 0 && inked.Min() >= 118 && inked.Max() < 260, $"text place for {word}: {(inked.Count > 0 ? $"{inked.Min()}-{inked.Max()}" : "nothing drawn")}");
            }
            return Task.CompletedTask;
        });

        await Test("screenshot editor saves over the screenshot or as a copy", async () =>
        {
            var settings = new Settings { DefaultFolder = Path.Combine(work, "edit"), SaveAs = "both", CopyScreenshot = false };
            var entry = (await Screenshots.TakeAsync(Picture(300, 200), settings)).Entry;
            var editor = new ShotEditorWindow(entry, await ShotEdits.LoadAsync(entry), settings);
            editor.Show();
            editor.Add(new CropEdit(new Int32Rect(0, 0, 150, 100)));
            editor.Add(new HighlightEdit(new Int32Rect(5, 5, 50, 20), Color.FromRgb(255, 242, 58)));
            editor.UndoLast();
            editor.SelectTool("text");
            editor.StartText(new Point(10, 10));
            editor.Writer.Text = "Note";
            Check(await editor.SaveAsync(false), "not saved");
            Check(ReferenceEquals(editor.Result, entry) && Engine.Load(entry.Image).PixelWidth == 150, "image not replaced");
            var page = await Engine.LoadPdfPageAsync(entry.Pdf);
            Check(Math.Abs(page.PixelWidth - 150) <= 1 && Math.Abs(page.PixelHeight - 100) <= 1, $"PDF not replaced: {page.PixelWidth}x{page.PixelHeight}");
            Check(Directory.GetFiles(Screenshots.Folder(settings), "*.tmp").Length == 0, "temporary file left");

            var copy = await ShotEdits.SaveAsync(entry, ShotEdits.Render(Engine.Load(entry.Image), [new CropEdit(new Int32Rect(0, 0, 80, 60))]), settings, true);
            Check(copy.Image != entry.Image && File.Exists(copy.Image) && File.Exists(copy.Pdf) && Engine.Load(copy.Image).PixelWidth == 80 && Engine.Load(entry.Image).PixelWidth == 150, "copy");

            // A screenshot saved only as PDF can be edited too.
            settings.SaveAs = "pdf";
            var only = (await Screenshots.TakeAsync(Picture(300, 200), settings)).Entry;
            var loaded = await ShotEdits.LoadAsync(only);
            Check(Math.Abs(loaded.PixelWidth - 300) <= 1, $"PDF page size {loaded.PixelWidth}");
            var changed = await ShotEdits.SaveAsync(only, ShotEdits.Render(loaded, [new CropEdit(new Int32Rect(0, 0, 100, 100))]), settings, false);
            Check(changed.Image == "" && Math.Abs((await Engine.LoadPdfPageAsync(changed.Pdf)).PixelWidth - 100) <= 1, "PDF-only edit");
        });

        await Test("new PDF downloads are noticed once finished", async () =>
        {
            var folder = Path.Combine(work, "downloads");
            Directory.CreateDirectory(folder);
            var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var watch = new DownloadWatcher(folder, seen.Enqueue);
            var body = Encoding.ASCII.GetBytes("%PDF-1.4 test");

            // The way browsers do it: a temporary name, renamed when complete.
            var part = Path.Combine(folder, "a.pdf.crdownload");
            File.WriteAllBytes(part, body);
            File.Move(part, Path.Combine(folder, "a.pdf"));
            // Written slowly under its final name: not reported while still open.
            var slow = Path.Combine(folder, "b.pdf");
            using (var file = new FileStream(slow, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                file.Write(body); file.Flush();
                await Task.Delay(2500);
                Check(!seen.Contains(slow), "reported while still downloading");
            }
            File.WriteAllText(Path.Combine(folder, "not-really.pdf"), "hello");
            File.WriteAllBytes(Path.Combine(folder, "c.txt"), body);
            var own = Path.Combine(folder, "own.pdf");
            DownloadWatcher.WroteOurselves(own);
            File.WriteAllBytes(own, body);
            // Saved into a subfolder, and converted by the app itself: both count.
            var sub = Directory.CreateDirectory(Path.Combine(folder, "sub")).FullName;
            File.WriteAllBytes(Path.Combine(sub, "d.pdf"), body);
            Engine.SaveImage(Picture(40, 30), Path.Combine(folder, "e.pdf"), new ConvertOptions("PDF", 80, new Resize()));
            await Task.Delay(3500);
            var names = seen.Select(Path.GetFileName).Order().ToArray();
            Check(names.SequenceEqual(["a.pdf", "b.pdf", "d.pdf", "e.pdf"]), "reported: " + string.Join(",", names));
            Check(DownloadWatcher.Roots([sub, folder, folder + "\\", ""]).Count == 1, "nested folders watched twice");
            Check(new Settings().CopyDownloadedPdfs && Directory.Exists(Path.GetDirectoryName(DownloadWatcher.DefaultFolder())), "defaults");
        });

        await Test("the screen can be copied and an area chosen", () =>
        {
            // The real screen copy is only measured here, never saved.
            var screen = Capture.Screen();
            Check(screen.PixelWidth > 0 && screen.PixelHeight > 0, "empty screen copy");
            var overlay = new SelectionWindow(Picture(400, 300), new Int32Rect(0, 0, 400, 300), 1, 1);
            overlay.Show();
            overlay.Complete(new Rect(10, 20, 100, 80));
            Check(overlay.Result is { PixelWidth: 100, PixelHeight: 80 }, "chosen area");
            return Task.CompletedTask;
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
                // Drawn through a brush so that a right-to-left window is not saved mirrored.
                var drawing = new DrawingVisual();
                using (var dc = drawing.RenderOpen())
                {
                    if (root.FlowDirection == FlowDirection.RightToLeft) dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, root.ActualWidth, 0));
                    dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                }
                bmp.Render(drawing);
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
            second.SettingsPage.ScrollToEnd();
            await Shot(second.Root, "12-settings-bottom");
            second.SettingsPage.ScrollToHome();
            var sections = second.SettingsStack.Children.OfType<System.Windows.Controls.Expander>().ToList();
            Check(sections.Count == 7 && sections.All(x => x.IsExpanded), "settings sections should all start open");
            second.SetSections(false);
            Check(sections.All(x => !x.IsExpanded) && Store.LoadSettings().DockedSections.Count == 7, "docking was not kept");
            await Shot(second.Root, "14-settings-docked");
            second.SetSections(true);
            Check(sections.All(x => x.IsExpanded) && Store.LoadSettings().DockedSections.Count == 0, "opening was not kept");
            second.Show("screenshots");
            await Shot(second.Root, "10-screenshots");
            var sample = new ShotEntry { Image = png, When = DateTime.Now };
            var shotEditor = new ShotEditorWindow(sample, Engine.Load(png), Store.LoadSettings());
            shotEditor.Show();
            var sw = Engine.Load(png).PixelWidth; var sh = Engine.Load(png).PixelHeight;
            shotEditor.Add(new HighlightEdit(new Int32Rect(sw / 10, sh / 5, sw / 2, sh / 6), Color.FromRgb(255, 242, 58)));
            shotEditor.Add(new TextEdit(new Point(sw / 10, sh / 2), "Note", sh / 10.0, Color.FromRgb(220, 38, 38)));
            await Shot(shotEditor.Root, "15-shot-editor");
            shotEditor.Discard();
            second.Show("settings");
            var editor = new EditorWindow(png, new ImageEdit());
            editor.Show();
            await Shot(editor.Root, "5-editor");
            editor.Close();

            // Arabic: switch with the real language button, then look at every page.
            second.ArabicChip.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(Store.LoadSettings().Language == "ar" && Lang.Arabic && second.FlowDirection == FlowDirection.RightToLeft, "Arabic was not applied");
            Check((string)second.ConvertButton.Content == "تحويل", "button not translated");
            await Shot(second.Root, "6-settings-arabic");
            second.Show("convert");
            await Shot(second.Root, "7-convert-arabic");
            second.Show("history");
            await Shot(second.Root, "8-history-arabic");
            second.Show("screenshots");
            await Shot(second.Root, "11-screenshots-arabic");
            second.Show("settings");
            second.SettingsPage.ScrollToEnd();
            await Shot(second.Root, "13-settings-bottom-arabic");
            second.SettingsPage.ScrollToHome();
            var arabicEditor = new EditorWindow(png, new ImageEdit());
            arabicEditor.Show();
            await Shot(arabicEditor.Root, "9-editor-arabic");
            arabicEditor.Close();
            second.EnglishChip.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(Store.LoadSettings().Language == "en" && second.FlowDirection == FlowDirection.LeftToRight && (string)second.ConvertButton.Content == "Convert", "English was not restored");
            second.Close(); main.Close();
        });

        log.AppendLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
        File.WriteAllText(Path.Combine(dir, "selftest.log"), log.ToString());
        return failures == 0 ? 0 : 1;
    }

    /// <summary>A small two-page document with headings, Arabic, a list, a table, a picture, a header and page numbers.</summary>
    static void WriteSampleDocx(string path, string picture)
    {
        const string ns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"";
        static string P(string text, string paragraph = "", string run = "") => $"<w:p><w:pPr>{paragraph}</w:pPr><w:r><w:rPr>{run}</w:rPr><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";
        static string Cell(string text, string properties = "") => $"<w:tc><w:tcPr>{properties}</w:tcPr>{P(text)}</w:tc>";
        const string item = "<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr>";
        var body = P("ABA Convert Word test", "<w:pStyle w:val=\"Heading1\"/>")
            + P("This paragraph checks that ordinary English text wraps across the page correctly and keeps its spacing. It is long enough to need a second line.")
            + P("مرحبا بكم، هذا اختبار للنص العربي من اليمين إلى اليسار.", "<w:bidi/>", "<w:rtl/><w:szCs w:val=\"28\"/>")
            + P("First list item", item) + P("Second list item", item)
            + "<w:tbl><w:tblPr><w:tblBorders><w:top w:val=\"single\"/></w:tblBorders></w:tblPr><w:tblGrid><w:gridCol w:w=\"4500\"/><w:gridCol w:w=\"4500\"/></w:tblGrid>"
            + "<w:tr>" + Cell("Name", "<w:shd w:fill=\"E7F2FE\"/>") + Cell("Value", "<w:shd w:fill=\"E7F2FE\"/>") + "</w:tr><w:tr>" + Cell("Pages") + Cell("Two") + "</w:tr>"
            + "<w:tr>" + Cell("A cell across both columns", "<w:gridSpan w:val=\"2\"/>") + "</w:tr></w:tbl>"
            + "<w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"2857500\" cy=\"1905000\"/><a:graphic><a:graphicData><pic:pic><pic:blipFill><a:blip r:embed=\"img\"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>"
            + "<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>" + P("Second page")
            + "<w:sectPr><w:headerReference w:type=\"default\" r:id=\"head\"/><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"708\" w:footer=\"708\"/></w:sectPr>";
        using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        void Add(string name, string xml)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + xml);
        }
        const string rels = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
        const string package = "http://schemas.openxmlformats.org/package/2006/relationships";
        Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"png\" ContentType=\"image/png\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
        Add("_rels/.rels", $"<Relationships xmlns=\"{package}\"><Relationship Id=\"doc\" Type=\"{rels}officeDocument\" Target=\"word/document.xml\"/></Relationships>");
        Add("word/document.xml", $"<w:document {ns}><w:body>{body}</w:body></w:document>");
        Add("word/_rels/document.xml.rels", $"<Relationships xmlns=\"{package}\"><Relationship Id=\"img\" Type=\"{rels}image\" Target=\"media/photo.png\"/><Relationship Id=\"head\" Type=\"{rels}header\" Target=\"header1.xml\"/></Relationships>");
        Add("word/header1.xml", $"<w:hdr {ns}><w:p><w:pPr><w:jc w:val=\"right\"/></w:pPr><w:r><w:t xml:space=\"preserve\">Page </w:t></w:r><w:fldSimple w:instr=\" PAGE \"/></w:p></w:hdr>");
        Add("word/styles.xml", $"<w:styles {ns}><w:docDefaults><w:rPrDefault><w:rPr><w:sz w:val=\"22\"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after=\"160\"/></w:pPr></w:pPrDefault></w:docDefaults><w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:rPr><w:b/><w:sz w:val=\"36\"/><w:color w:val=\"0A7CF0\"/></w:rPr></w:style></w:styles>");
        Add("word/numbering.xml", $"<w:numbering {ns}><w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/><w:pPr><w:ind w:left=\"720\" w:hanging=\"360\"/></w:pPr></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num></w:numbering>");
        zip.CreateEntryFromFile(picture, "word/media/photo.png");
    }
}
