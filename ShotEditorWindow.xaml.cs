using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ABAConvert;

public partial class ShotEditorWindow : Window
{
    static readonly Color[] Markers = [Color.FromRgb(0xFF, 0xF2, 0x3A), Color.FromRgb(0x8D, 0xF5, 0x7A), Color.FromRgb(0xFF, 0x9E, 0xCF), Color.FromRgb(0x8F, 0xD8, 0xFF)];
    static readonly Color[] Inks = [Color.FromRgb(0xDC, 0x26, 0x26), Color.FromRgb(0x11, 0x18, 0x27), Colors.White, Color.FromRgb(0x25, 0x63, 0xEB)];

    readonly ShotEntry entry;
    readonly Settings settings;
    readonly BitmapSource source;
    readonly List<ShotEdit> edits = new();
    BitmapSource current;
    Color marker = Markers[0], ink = Inks[0];
    double sizeStep = 1.6;
    string tool = "highlight";
    Point start, writeAt;
    bool dragging, saved, saving;

    /// <summary>The screenshot that was saved: the same one, or a new one when saved as a copy.</summary>
    public ShotEntry? Result { get; private set; }

    public ShotEditorWindow(ShotEntry entry, BitmapSource picture, Settings settings)
    {
        InitializeComponent();
        this.entry = entry; this.settings = settings;
        source = current = picture;
        Lang.Apply(this);
        ShowColors();
        Show(current);
    }

    void Show(BitmapSource picture)
    {
        current = picture;
        Preview.Source = picture;
        Preview.Width = Overlay.Width = picture.PixelWidth;
        Preview.Height = Overlay.Height = picture.PixelHeight;
        UndoButton.IsEnabled = edits.Count > 0;
        Selection.Visibility = Visibility.Collapsed;
        Info.Text = Lang.T(tool == "text" ? "Click on the picture and type. Press Enter to place the text." : tool == "crop" ? "Drag over the part to keep." : "Drag over what you want to highlight.");
        Sizes.Visibility = tool == "text" ? Visibility.Visible : Visibility.Collapsed;
        Swatches.Visibility = tool == "crop" ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Text grows with the picture, so it can be read on a large screenshot too.</summary>
    double TextSize => Math.Round(Math.Clamp(current.PixelWidth / 80.0, 14, 40) * sizeStep);

    void ShowColors()
    {
        Swatches.Children.Clear();
        var chosen = tool == "text" ? ink : marker;
        foreach (var color in tool == "text" ? Inks : Markers)
        {
            var swatch = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(color), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand, BorderThickness = new Thickness(color == chosen ? 3 : 1), BorderBrush = (Brush)FindResource(color == chosen ? "Accent" : "Line") };
            swatch.MouseLeftButtonUp += (_, _) => PickColor(color);
            Swatches.Children.Add(swatch);
        }
    }

    void PickColor(Color color)
    {
        if (tool == "text") ink = color; else marker = color;
        if (Writer.Visibility == Visibility.Visible) Writer.Foreground = new SolidColorBrush(ink);
        ShowColors();
    }

    void ToolPicked(object sender, RoutedEventArgs e) => SelectTool((string)((RadioButton)sender).Tag);

    public void SelectTool(string name)
    {
        CommitText();
        tool = name;
        (name == "crop" ? CropTool : name == "text" ? TextTool : HighlightTool).IsChecked = true;
        ShowColors();
        Show(current);
    }

    void SizePicked(object sender, RoutedEventArgs e)
    {
        sizeStep = double.Parse((string)((RadioButton)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);
        if (Writer.Visibility == Visibility.Visible) Writer.FontSize = TextSize;
    }

    /// <summary>Adds one change and redraws.</summary>
    public void Add(ShotEdit edit)
    {
        edits.Add(edit);
        Show(ShotEdits.Render(current, [edit]));
    }

    void Undo(object sender, RoutedEventArgs e) => UndoLast();

    public void UndoLast()
    {
        if (Writer.Visibility == Visibility.Visible) { CancelText(); return; }
        if (edits.Count == 0) return;
        edits.RemoveAt(edits.Count - 1);
        Show(ShotEdits.Render(source, edits));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && Writer.Visibility != Visibility.Visible) { UndoLast(); e.Handled = true; }
    }

    Point Clamp(Point p) => new(Math.Clamp(p.X, 0, current.PixelWidth), Math.Clamp(p.Y, 0, current.PixelHeight));

    void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (Writer.IsMouseOver) return;
        var at = Clamp(e.GetPosition(Overlay));
        if (tool == "text")
        {
            CommitText();
            StartText(at);
            e.Handled = true;
            return;
        }
        start = at;
        dragging = true;
        Selection.Fill = new SolidColorBrush(tool == "highlight" ? Color.FromArgb(0x66, marker.R, marker.G, marker.B) : Color.FromArgb(0x33, 0x0A, 0x7C, 0xF0));
        Selection.Stroke = tool == "crop" ? (Brush)FindResource("Accent") : null;
        // The picture may be shown smaller than it is, so the outline is made thicker to stay visible.
        Selection.StrokeThickness = Math.Max(2, current.PixelWidth / 500.0);
        Selection.Width = Selection.Height = 0;
        Overlay.CaptureMouse();
    }

    void Drag(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        var r = new Rect(start, Clamp(e.GetPosition(Overlay)));
        Canvas.SetLeft(Selection, r.X); Canvas.SetTop(Selection, r.Y);
        Selection.Width = r.Width; Selection.Height = r.Height;
        Selection.Visibility = Visibility.Visible;
    }

    void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        Overlay.ReleaseMouseCapture();
        Selection.Visibility = Visibility.Collapsed;
        var r = new Rect(start, Clamp(e.GetPosition(Overlay)));
        if (r.Width < 5 || r.Height < 5) return;
        var area = new Int32Rect((int)r.X, (int)r.Y, (int)Math.Round(r.Width), (int)Math.Round(r.Height));
        Add(tool == "crop" ? new CropEdit(area) : new HighlightEdit(area, marker));
    }

    public void StartText(Point at)
    {
        writeAt = at;
        Canvas.SetLeft(Writer, at.X - 1); Canvas.SetTop(Writer, at.Y - 1);
        Writer.Text = "";
        Writer.FontSize = TextSize;
        Writer.Foreground = new SolidColorBrush(ink);
        Writer.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => Writer.Focus());
    }

    void WriterKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift) { CommitText(); e.Handled = true; }
        else if (e.Key == Key.Escape) { CancelText(); e.Handled = true; }
    }

    void CancelText() => Writer.Visibility = Visibility.Collapsed;

    public void CommitText()
    {
        if (Writer.Visibility != Visibility.Visible) return;
        Writer.Visibility = Visibility.Collapsed;
        var text = Writer.Text.TrimEnd();
        if (text.Length > 0) Add(new TextEdit(writeAt, text, Writer.FontSize, ink));
    }

    async void Save(object sender, RoutedEventArgs e) => await SaveAsync(false);
    async void SaveCopy(object sender, RoutedEventArgs e) => await SaveAsync(true);

    public async Task<bool> SaveAsync(bool asCopy)
    {
        if (saving) return false;
        CommitText();
        saving = true;
        SaveButton.IsEnabled = CopyButton.IsEnabled = false;
        try
        {
            Result = await ShotEdits.SaveAsync(entry, current, settings, asCopy);
            saved = true;
            saving = false;
            Close();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            saving = false;
            SaveButton.IsEnabled = CopyButton.IsEnabled = true;
            MessageBox.Show(this, ex.Message, Lang.T("Edit screenshot"));
            return false;
        }
    }

    void CancelClicked(object sender, RoutedEventArgs e)
    {
        if (Writer.Visibility == Visibility.Visible) CancelText();
        else Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (saving) { e.Cancel = true; return; }
        if (!saved && edits.Count > 0 && MessageBox.Show(this, Lang.T("Close without saving your changes?"), Lang.T("Edit screenshot"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            e.Cancel = true;
    }

    /// <summary>For the build's tests: close without asking.</summary>
    public void Discard() { edits.Clear(); Close(); }
}
