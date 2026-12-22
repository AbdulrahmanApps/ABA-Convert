using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ABAConvert;

public enum FileKind { Image, Pdf, Text, Word }

/// <summary>Edits applied in order: rotate, flip, crop, grayscale. Crop is in fractions of the rotated image.</summary>
public record ImageEdit(int Turns = 0, bool FlipX = false, bool FlipY = false, Rect? Crop = null, bool Gray = false)
{
    public bool IsEmpty => this == new ImageEdit();

    public ImageEdit RotateBy(int quarterTurns)
    {
        var e = this;
        for (int i = 0; i < ((quarterTurns % 4) + 4) % 4; i++)
        {
            Rect? c = e.Crop is Rect r ? new Rect(Math.Max(0, 1 - r.Y - r.Height), r.X, r.Height, r.Width) : null;
            e = e with { Turns = (e.Turns + 1) % 4, FlipX = e.FlipY, FlipY = e.FlipX, Crop = c };
        }
        return e;
    }

    public ImageEdit Mirror() => this with
    {
        FlipX = !FlipX,
        Crop = Crop is Rect r ? new Rect(Math.Max(0, 1 - r.X - r.Width), r.Y, r.Width, r.Height) : null
    };

    /// <summary>Crops inside the area that is currently visible.</summary>
    public ImageEdit CropVisible(Rect s)
    {
        var b = Crop ?? new Rect(0, 0, 1, 1);
        return this with { Crop = new Rect(b.X + s.X * b.Width, b.Y + s.Y * b.Height, s.Width * b.Width, s.Height * b.Height) };
    }
}

/// <summary>Scale in percent, or a limit for the longest side in pixels. Zero means unused.</summary>
public record Resize(int Percent = 0, int MaxSide = 0);

public record ConvertOptions(string Format, int Quality, Resize Resize);

public record ConvertItem(string Path, FileKind Kind, ImageEdit Edit);

public static class Engine
{
    public static readonly string[] AllFormats = ["JPG", "PNG", "PDF", "BMP", "TIFF", "GIF", "ICO"];

    public static string[] FormatsFor(FileKind kind) => kind switch
    {
        FileKind.Image => AllFormats,
        FileKind.Pdf => ["JPG", "PNG", "BMP", "TIFF"],
        _ => ["PDF"]
    };

    public static FileKind? Detect(string path)
    {
        var head = new byte[5];
        using (var fs = File.OpenRead(path))
            if (fs.ReadAtLeast(head, 5, false) == 5 && Encoding.ASCII.GetString(head) == "%PDF-") return FileKind.Pdf;
        if (System.IO.Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase)) return FileKind.Text;
        if (Docx.IsDocx(path)) return FileKind.Word;
        try
        {
            using var fs = File.OpenRead(path);
            BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            return FileKind.Image;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException) { return null; }
    }

    public static BitmapSource Load(string path, int decodeWidth = 0)
    {
        int orientation = 1;
        using (var fs = File.OpenRead(path))
        {
            var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            try
            {
                if (frame.Metadata is BitmapMetadata m && m.GetQuery("/app1/ifd/{ushort=274}") is ushort o) orientation = o;
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        }
        BitmapSource img;
        using (var fs = File.OpenRead(path))
        {
            if (decodeWidth > 0)
            {
                var b = new BitmapImage();
                b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = decodeWidth; b.StreamSource = fs; b.EndInit();
                img = b;
            }
            else img = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        }
        img.Freeze();
        // Apply the camera orientation tag so photos are not sideways.
        var fix = orientation switch
        {
            2 => new ImageEdit(0, true),
            3 => new ImageEdit(2),
            4 => new ImageEdit(0, false, true),
            5 => new ImageEdit(1, true),
            6 => new ImageEdit(1),
            7 => new ImageEdit(3, true),
            8 => new ImageEdit(3),
            _ => new ImageEdit()
        };
        return Apply(img, fix);
    }

    static BitmapSource Transformed(BitmapSource img, Transform t)
    {
        var r = new TransformedBitmap(img, t); r.Freeze(); return r;
    }

    public static BitmapSource Apply(BitmapSource img, ImageEdit e)
    {
        if (e.Turns != 0) img = Transformed(img, new RotateTransform(e.Turns * 90));
        if (e.FlipX || e.FlipY) img = Transformed(img, new ScaleTransform(e.FlipX ? -1 : 1, e.FlipY ? -1 : 1));
        if (e.Crop is Rect c)
        {
            int x = Math.Clamp((int)Math.Round(c.X * img.PixelWidth), 0, img.PixelWidth - 1);
            int y = Math.Clamp((int)Math.Round(c.Y * img.PixelHeight), 0, img.PixelHeight - 1);
            int w = Math.Clamp((int)Math.Round(c.Width * img.PixelWidth), 1, img.PixelWidth - x);
            int h = Math.Clamp((int)Math.Round(c.Height * img.PixelHeight), 1, img.PixelHeight - y);
            var cropped = new CroppedBitmap(img, new Int32Rect(x, y, w, h)); cropped.Freeze(); img = cropped;
        }
        if (e.Gray) img = Pixels(img, p =>
        {
            for (int i = 0; i < p.Length; i += 4)
                p[i] = p[i + 1] = p[i + 2] = (byte)(p[i] * 0.114 + p[i + 1] * 0.587 + p[i + 2] * 0.299);
        });
        return img;
    }

    static BitmapSource Pixels(BitmapSource img, Action<byte[]> change)
    {
        var src = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight, stride = checked(w * 4);
        var data = new byte[checked(stride * h)];
        src.CopyPixels(data, stride, 0);
        change(data);
        var r = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, data, stride); r.Freeze(); return r;
    }

    /// <summary>Places transparent areas on white, for formats without transparency.</summary>
    static BitmapSource OnWhite(BitmapSource img) => Pixels(img, p =>
    {
        for (int i = 0; i < p.Length; i += 4)
        {
            int a = p[i + 3];
            for (int k = 0; k < 3; k++) p[i + k] = (byte)((p[i + k] * a + 255 * (255 - a)) / 255);
            p[i + 3] = 255;
        }
    });

    public static BitmapSource Scale(BitmapSource img, Resize r)
    {
        double s = 1;
        if (r.Percent > 0) s = r.Percent / 100.0;
        else if (r.MaxSide > 0) s = Math.Min(1, (double)r.MaxSide / Math.Max(img.PixelWidth, img.PixelHeight));
        return Math.Abs(s - 1) < 0.0001 ? img : Transformed(img, new ScaleTransform(s, s));
    }

    static JpegPage ToJpeg(BitmapSource img, int quality)
    {
        var enc = new JpegBitmapEncoder { QualityLevel = quality };
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(OnWhite(img), PixelFormats.Bgr24, null, 0)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return new JpegPage(ms.ToArray(), img.PixelWidth, img.PixelHeight);
    }

    public static void SaveImage(BitmapSource img, string dest, ConvertOptions o)
    {
        if (o.Format == "PDF") { PdfWriter.Write(dest, [ToJpeg(img, o.Quality)]); return; }
        if (o.Format == "ICO") { SaveIcon(img, dest); return; }
        BitmapEncoder enc = o.Format switch
        {
            "JPG" => new JpegBitmapEncoder { QualityLevel = o.Quality },
            "PNG" => new PngBitmapEncoder(),
            "BMP" => new BmpBitmapEncoder(),
            "TIFF" => new TiffBitmapEncoder(),
            "GIF" => new GifBitmapEncoder(),
            _ => throw new NotSupportedException($"Unknown format {o.Format}")
        };
        if (o.Format is "JPG" or "BMP") img = OnWhite(img);
        enc.Frames.Add(BitmapFrame.Create(img));
        using var ms = new MemoryStream();
        enc.Save(ms);
        using var fs = new FileStream(dest, FileMode.CreateNew);
        ms.WriteTo(fs);
    }

    static void SaveIcon(BitmapSource img, string dest)
    {
        int side = Math.Max(img.PixelWidth, img.PixelHeight);
        if (side > 256) img = Scale(img, new Resize(MaxSide: 256));
        int w = Math.Min(img.PixelWidth, 256), h = Math.Min(img.PixelHeight, 256), s = Math.Max(w, h);
        var src = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        var data = new byte[s * s * 4];
        src.CopyPixels(new Int32Rect(0, 0, w, h), data, s * 4, ((s - h) / 2) * s * 4 + ((s - w) / 2) * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(s, s, 96, 96, PixelFormats.Bgra32, null, data, s * 4)));
        using var png = new MemoryStream();
        enc.Save(png);
        using var bw = new BinaryWriter(new FileStream(dest, FileMode.CreateNew));
        bw.Write((short)0); bw.Write((short)1); bw.Write((short)1);
        bw.Write((byte)(s == 256 ? 0 : s)); bw.Write((byte)(s == 256 ? 0 : s)); bw.Write((byte)0); bw.Write((byte)0);
        bw.Write((short)1); bw.Write((short)32); bw.Write((int)png.Length); bw.Write(22);
        bw.Write(png.ToArray());
    }

    static async Task<List<BitmapSource>> TextPages(string path)
    {
        var text = await File.ReadAllTextAsync(path);
        if (text.Length > 200_000) throw new InvalidOperationException("Text files up to 200,000 characters are supported.");
        var done = new TaskCompletionSource<List<BitmapSource>>();
        var thread = new Thread(() =>
        {
            try { done.SetResult(RenderText(text)); }
            catch (Exception e) { done.SetException(e); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return await done.Task;
    }

    static List<BitmapSource> RenderText(string text)
    {
        const int width = 1240, height = 1754, margin = 100, scale = 1;
        bool rtl = text.FirstOrDefault(char.IsLetter) is >= '֐' and <= 'ࣿ';
        FormattedText Make(string s) => new(s, CultureInfo.CurrentCulture, rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 24, Brushes.Black, scale) { MaxTextWidth = width - 2 * margin };
        var pages = new List<BitmapSource>();
        DrawingVisual visual = new(); DrawingContext dc = null!; double y = 0;
        void Open() { visual = new DrawingVisual(); dc = visual.RenderOpen(); dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height)); y = margin; }
        void Close()
        {
            dc.Close();
            var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual); bmp.Freeze(); pages.Add(bmp);
            if (pages.Count > 200) throw new InvalidOperationException("The text is longer than 200 pages.");
        }
        Open();
        foreach (var raw in text.Replace("\r", "").Replace("\t", "    ").Split('\n'))
        {
            var rest = raw;
            do
            {
                // Very long paragraphs are split so that no block is taller than a page.
                int take = Math.Min(rest.Length, 2000);
                if (take < rest.Length) { int space = rest.LastIndexOf(' ', take - 1); if (space > 0) take = space + 1; }
                var line = Make(take == 0 ? " " : rest[..take]);
                rest = rest[take..];
                if (y + line.Height > height - margin && y > margin) { Close(); Open(); }
                dc.DrawText(line, new Point(rtl ? width - margin : margin, y));
                y += line.Height;
            } while (rest.Length > 0);
        }
        Close();
        return pages;
    }

    /// <summary>The first page of a PDF at its own pixel size (a screenshot's PDF gives back exactly its picture's size).</summary>
    public static async Task<BitmapSource> LoadPdfPageAsync(string path)
    {
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(System.IO.Path.GetFullPath(path));
        var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
        using var page = pdf.GetPage(0);
        using var mem = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var options = new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)Math.Clamp(Math.Round(page.Size.Width), 1, 12000) };
        await page.RenderToStreamAsync(mem, options);
        mem.Seek(0);
        using var reader = new Windows.Storage.Streams.DataReader(mem.GetInputStreamAt(0));
        await reader.LoadAsync((uint)mem.Size);
        var bytes = new byte[(int)mem.Size];
        reader.ReadBytes(bytes);
        using var ms = new MemoryStream(bytes);
        var frame = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        frame.Freeze();
        return frame;
    }

    static async IAsyncEnumerable<BitmapSource> PdfPages(string path)
    {
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(System.IO.Path.GetFullPath(path));
        var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
        for (uint i = 0; i < pdf.PageCount; i++)
        {
            using var page = pdf.GetPage(i);
            using var mem = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            // Render at twice screen resolution so text stays sharp.
            var options = new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)Math.Min(6000, page.Size.Width * 2) };
            await page.RenderToStreamAsync(mem, options);
            mem.Seek(0);
            using var reader = new Windows.Storage.Streams.DataReader(mem.GetInputStreamAt(0));
            await reader.LoadAsync((uint)mem.Size);
            var bytes = new byte[(int)mem.Size];
            reader.ReadBytes(bytes);
            using var ms = new MemoryStream(bytes);
            var frame = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            frame.Freeze();
            yield return frame;
        }
    }

    /// <summary>Converts one file. Returns the files that were created. Existing files are never overwritten.</summary>
    public static async Task<List<string>> ConvertAsync(ConvertItem item, string dest, ConvertOptions o, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var made = new List<string>();
        if (item.Kind == FileKind.Image)
        {
            var path = Paths.Unique(dest);
            SaveImage(Scale(Apply(Load(item.Path), item.Edit), o.Resize), path, o);
            made.Add(path);
        }
        else if (item.Kind == FileKind.Word)
        {
            var path = Paths.Unique(dest);
            await Docx.ToPdfAsync(item.Path, path, o.Quality, token);
            made.Add(path);
        }
        else if (item.Kind == FileKind.Text)
        {
            var path = Paths.Unique(dest);
            PdfWriter.Write(path, (await TextPages(item.Path)).Select(p => ToJpeg(p, o.Quality)).ToList());
            made.Add(path);
        }
        else
        {
            var dir = System.IO.Path.GetDirectoryName(dest)!;
            var name = System.IO.Path.GetFileNameWithoutExtension(dest);
            var ext = System.IO.Path.GetExtension(dest);
            BitmapSource? first = null; int n = 0;
            string Save(BitmapSource page, string file) { var p = Paths.Unique(file); SaveImage(Scale(page, o.Resize), p, o); made.Add(p); return p; }
            string Numbered(int i) => System.IO.Path.Combine(dir, $"{name}-{i:D3}{ext}");
            await foreach (var page in PdfPages(item.Path))
            {
                token.ThrowIfCancellationRequested();
                n++;
                if (n == 1) { first = page; continue; }
                if (n == 2) Save(first!, Numbered(1));
                Save(page, Numbered(n));
            }
            if (n == 1) Save(first!, dest);
        }
        return made;
    }

    public static string CombinePdf(IReadOnlyList<ConvertItem> items, string dest, ConvertOptions o, CancellationToken token, Action<int>? progress = null)
    {
        var pages = new List<JpegPage>();
        for (int i = 0; i < items.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            pages.Add(ToJpeg(Scale(Apply(Load(items[i].Path), items[i].Edit), o.Resize), o.Quality));
            progress?.Invoke(i + 1);
        }
        var path = Paths.Unique(dest);
        PdfWriter.Write(path, pages);
        return path;
    }
}
