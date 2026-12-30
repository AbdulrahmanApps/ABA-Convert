using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ABAConvert;

/// <summary>One change made in the screenshot editor. Positions are pixels of the picture as it was when the change was made.</summary>
public abstract record ShotEdit;
public sealed record CropEdit(Int32Rect Area) : ShotEdit;
public sealed record HighlightEdit(Int32Rect Area, Color Color) : ShotEdit;
public sealed record TextEdit(Point At, string Text, double Size, Color Color) : ShotEdit;

/// <summary>Applies the editor's changes and writes the result back. Only the list of changes is kept while editing, not copies of the picture.</summary>
public static class ShotEdits
{
    public static BitmapSource Render(BitmapSource source, IEnumerable<ShotEdit> edits)
    {
        var picture = source;
        foreach (var edit in edits)
            picture = edit switch
            {
                CropEdit c => Crop(picture, c.Area),
                HighlightEdit h => Highlight(picture, h),
                TextEdit t => Write(picture, t),
                _ => picture
            };
        return picture;
    }

    /// <summary>The part of an area that lies inside the picture, or an empty area.</summary>
    static Int32Rect Inside(Int32Rect a, BitmapSource img)
    {
        int x = Math.Max(0, a.X), y = Math.Max(0, a.Y);
        int w = Math.Min(img.PixelWidth, a.X + a.Width) - x, h = Math.Min(img.PixelHeight, a.Y + a.Height) - y;
        return w > 0 && h > 0 ? new Int32Rect(x, y, w, h) : Int32Rect.Empty;
    }

    static BitmapSource Crop(BitmapSource img, Int32Rect area)
    {
        var a = Inside(area, img);
        if (a.IsEmpty) return img;
        var cut = new CroppedBitmap(img, a); cut.Freeze(); return cut;
    }

    /// <summary>Like a marker pen: the colours are multiplied, so dark text stays dark and light paper takes the colour.</summary>
    static BitmapSource Highlight(BitmapSource img, HighlightEdit h)
    {
        var a = Inside(h.Area, img);
        if (a.IsEmpty) return img;
        var src = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        int stride = checked(src.PixelWidth * 4);
        var data = new byte[checked(stride * src.PixelHeight)];
        src.CopyPixels(data, stride, 0);
        for (int y = a.Y; y < a.Y + a.Height; y++)
            for (int i = y * stride + a.X * 4, end = i + a.Width * 4; i < end; i += 4)
            {
                data[i] = (byte)(data[i] * h.Color.B / 255);
                data[i + 1] = (byte)(data[i + 1] * h.Color.G / 255);
                data[i + 2] = (byte)(data[i + 2] * h.Color.R / 255);
            }
        var result = BitmapSource.Create(src.PixelWidth, src.PixelHeight, 96, 96, PixelFormats.Bgra32, null, data, stride);
        result.Freeze();
        return result;
    }

    public static bool RightToLeft(string text) => text.FirstOrDefault(char.IsLetter) is >= '\u0590' and <= '\u08FF';

    static BitmapSource Write(BitmapSource img, TextEdit t)
    {
        var rtl = RightToLeft(t.Text);
        var text = new FormattedText(t.Text, CultureInfo.CurrentCulture, rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), t.Size, new SolidColorBrush(t.Color), 1.0);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(img, new Rect(0, 0, img.PixelWidth, img.PixelHeight));
            // Right-to-left text is drawn from its right edge; either way it starts where the person clicked.
            dc.DrawText(text, new Point(rtl ? t.At.X + text.WidthIncludingTrailingWhitespace : t.At.X, t.At.Y));
        }
        var result = new RenderTargetBitmap(img.PixelWidth, img.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }

    /// <summary>The picture of a screenshot: its image, or the page of its PDF when only a PDF was saved.</summary>
    public static async Task<BitmapSource> LoadAsync(ShotEntry entry) =>
        entry.Image.Length > 0 ? Engine.Load(entry.Image) : await Engine.LoadPdfPageAsync(entry.Pdf);

    /// <summary>Writes the edited picture over the screenshot (its image and its PDF, whichever it has), or as a new screenshot.</summary>
    public static async Task<ShotEntry> SaveAsync(ShotEntry entry, BitmapSource picture, Settings s, bool asCopy)
    {
        var quality = (int)Math.Clamp(s.Quality, 10, 100);
        bool hasImage = entry.Image.Length > 0, hasPdf = entry.Pdf.Length > 0 && File.Exists(entry.Pdf);
        string image = entry.Image, pdf = hasPdf ? entry.Pdf : "";
        if (asCopy)
        {
            image = hasImage ? Edited(entry.Image) : "";
            pdf = hasPdf ? Edited(entry.Pdf) : "";
        }
        await Task.Run(() =>
        {
            if (hasImage) Replace(picture, image, "PNG", quality);
            if (hasPdf) Replace(picture, pdf, "PDF", quality);
        });
        if (asCopy) return new ShotEntry { Image = image, Pdf = pdf, When = DateTime.Now };
        entry.Pdf = pdf;
        return entry;
    }

    static string Edited(string path) =>
        Paths.Unique(Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "_edited" + Path.GetExtension(path)));

    /// <summary>Writes next to the file first, so a failure never leaves half a screenshot.</summary>
    static void Replace(BitmapSource picture, string dest, string format, int quality)
    {
        var temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Engine.SaveImage(picture, temp, new ConvertOptions(format, quality, new Resize()));
            if (format == "PDF") DownloadWatcher.WroteOurselves(dest);
            File.Move(temp, dest, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
