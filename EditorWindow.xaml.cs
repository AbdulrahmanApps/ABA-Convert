using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace ABAConvert;

public partial class EditorWindow : Window
{
    readonly BitmapSource source;
    Point start;
    bool dragging;
    public ImageEdit Result { get; private set; }

    public EditorWindow(string path, ImageEdit edit)
    {
        InitializeComponent();
        source = Engine.Load(path);
        Result = edit;
        Lang.Apply(this);
        Overlay.SizeChanged += (_, _) => ClearSelection();
        Refresh();
    }

    void Refresh()
    {
        var img = Engine.Apply(source, Result);
        Preview.Source = img;
        Gray.IsChecked = Result.Gray;
        Info.Text = Lang.F("{0} × {1} px. Drag on the image to select a crop area.", img.PixelWidth, img.PixelHeight);
        ClearSelection();
    }

    void ClearSelection()
    {
        Selection.Visibility = Visibility.Collapsed;
        CropButton.IsEnabled = false;
    }

    Point Clamp(Point p) => new(Math.Clamp(p.X, 0, Overlay.ActualWidth), Math.Clamp(p.Y, 0, Overlay.ActualHeight));

    void StartSelect(object sender, MouseButtonEventArgs e)
    {
        ClearSelection();
        start = Clamp(e.GetPosition(Overlay));
        dragging = true;
        Overlay.CaptureMouse();
    }

    void DragSelect(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        var r = new Rect(start, Clamp(e.GetPosition(Overlay)));
        Canvas.SetLeft(Selection, r.X); Canvas.SetTop(Selection, r.Y);
        Selection.Width = r.Width; Selection.Height = r.Height;
        Selection.Visibility = Visibility.Visible;
    }

    void EndSelect(object sender, MouseButtonEventArgs e)
    {
        dragging = false;
        Overlay.ReleaseMouseCapture();
        CropButton.IsEnabled = Selection.Visibility == Visibility.Visible && Selection.Width > 4 && Selection.Height > 4;
    }

    void Crop(object sender, RoutedEventArgs e)
    {
        double w = Overlay.ActualWidth, h = Overlay.ActualHeight;
        if (w <= 0 || h <= 0) return;
        Result = Result.CropVisible(new Rect(Canvas.GetLeft(Selection) / w, Canvas.GetTop(Selection) / h, Selection.Width / w, Selection.Height / h));
        Refresh();
    }

    void RotateLeft(object sender, RoutedEventArgs e) { Result = Result.RotateBy(-1); Refresh(); }
    void RotateRight(object sender, RoutedEventArgs e) { Result = Result.RotateBy(1); Refresh(); }
    void Flip(object sender, RoutedEventArgs e) { Result = Result.Mirror(); Refresh(); }
    void ToggleGray(object sender, RoutedEventArgs e) { Result = Result with { Gray = Gray.IsChecked == true }; Refresh(); }
    void Reset(object sender, RoutedEventArgs e) { Result = new ImageEdit(); Refresh(); }
    void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
