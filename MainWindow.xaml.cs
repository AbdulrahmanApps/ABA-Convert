using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ABAConvert;

public class QueueItem
{
    public required string Path { get; init; }
    public required FileKind Kind { get; init; }
    public ImageEdit Edit { get; set; } = new();
    public BitmapSource? Thumb { get; set; }
    public bool Temporary { get; init; }
}

public partial class MainWindow : Window
{
    readonly Settings settings = Store.LoadSettings();
    UpdateResult? update;
    readonly List<ShotEntry> shots = Store.LoadShots();
    readonly HotkeyHost hotkeys;
    bool recording, shooting, quitting;
    /// <summary>True only in the real app: closing the window then keeps ABA Convert running in the tray.</summary>
    public static bool TrayEnabled { get; set; }
    public event Action? HiddenToTray, LanguageChanged;
    readonly List<HistoryEntry> history = Store.LoadHistory();
    readonly List<QueueItem> queue = new();
    CancellationTokenSource? running;
    string format;
    bool ready;

    public MainWindow()
    {
        InitializeComponent();
        format = settings.LastFormat;
        Quality.Value = Math.Clamp(settings.Quality, 10, 100);
        QualityText.Text = $"{Quality.Value:0}%";
        UseDefault.IsChecked = settings.UseDefaultFolder;
        OpenAfter.IsChecked = settings.OpenFolderAfter;
        FolderBox.Text = settings.DefaultFolder;
        ShotEnabled.IsChecked = settings.ScreenshotsEnabled;
        CopyPhoto.IsChecked = settings.CopyScreenshot && settings.CopyAs != "pdf";
        CopyPdf.IsChecked = settings.CopyScreenshot && settings.CopyAs == "pdf";
        CopyNone.IsChecked = !settings.CopyScreenshot;
        SavePdf.IsChecked = settings.SaveAs == "pdf";
        SaveBoth.IsChecked = settings.SaveAs == "both";
        SavePhoto.IsChecked = settings.SaveAs is not ("pdf" or "both");
        foreach (var section in SettingsStack.Children.OfType<Expander>())
            if (section.Tag is string name && settings.DockedSections.Contains(name)) section.IsExpanded = false;
        sectionsReady = true;
        TrayCheck.IsChecked = settings.KeepInTray;
        DownloadCheck.IsChecked = settings.CopyDownloadedPdfs;
        ApplyDownloadWatch();
        hotkeys = new HotkeyHost(this);
        hotkeys.Pressed += () => TakeScreenshot();
        PreviewKeyDown += RecordKey;
                foreach (var f in Engine.AllFormats)
        {
            var c = new CheckBox { Content = f, IsChecked = !settings.HiddenFormats.Contains(f), Margin = new Thickness(0, 0, 20, 8) };
            c.Click += (_, _) =>
            {
                settings.HiddenFormats.Remove(f);
                if (c.IsChecked != true) settings.HiddenFormats.Add(f);
                SaveSettings(); RefreshOptions();
            };
            FormatPrefs.Children.Add(c);
        }
        InputBindings.Add(new KeyBinding(new Command(() => { if (running == null) Browse(this, new RoutedEventArgs()); }), Key.O, ModifierKeys.Control));
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && ConvertPage.IsVisible && running == null && !Clipboard.ContainsText())
            { Paste(this, new RoutedEventArgs()); e.Handled = true; }
        };
        Closing += (_, e) =>
        {
            if (TrayEnabled && settings.KeepInTray && !quitting)
            {
                e.Cancel = true;
                Hide();
                MemoryTrim.Soon();
                if (!settings.TrayHinted) { settings.TrayHinted = true; SaveSettings(); HiddenToTray?.Invoke(); }
                return;
            }
            if (running == null) return;
            running.Cancel(); e.Cancel = true; Status.Text = Lang.T("Cancelling. Close the window again in a moment.");
        };
        Closed += (_, _) => { StopDownloadWatch(); hotkeys.Dispose(); foreach (var q in queue) DeleteTemporary(q); };
        var credit = Credit.Create();
        credit.FlowDirection = FlowDirection.LeftToRight;
        SettingsStack.Children.Add(credit);
        EnglishChip.IsChecked = !Lang.Arabic; ArabicChip.IsChecked = Lang.Arabic;
        ready = true;
        Translate();
    }

    /// <summary>Applies the chosen language and direction to everything, then rebuilds the parts made in code.</summary>
    public void Translate()
    {
        Lang.Apply(this, Queue, HistoryList, ShotsList, Formats, FormatPrefs, EnglishChip, ArabicChip);
        VersionLabel.Text = Lang.F("Version {0}", Updates.Current);
        if (update == null) UpdateText.Text = Lang.F("You are using version {0}.", Updates.Current);
        else ShowUpdate();
        Status.Text = "";
        LanguageChanged?.Invoke();
        QualityText.FlowDirection = FolderBox.FlowDirection = FlowDirection.LeftToRight;
        RefreshQueue();
        RefreshHistory();
        RefreshShots();
        if (!recording) ApplyHotkey();
    }

    void LanguagePicked(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        settings.Language = (string)((FrameworkElement)sender).Tag;
        Lang.Use(settings.Language);
        SaveSettings();
        Translate();
    }

    sealed class Command(Action run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
    }

    public void Show(string page)
    {
        (page == "history" ? NavHistory : page == "screenshots" ? NavShots : page == "settings" ? NavSettings : NavConvert).IsChecked = true;
    }

    void Navigate(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        if (recording) StopRecording();
        ShotsPage.Visibility = NavShots.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (ShotsPage.Visibility == Visibility.Visible) RefreshShots();
        ConvertPage.Visibility = NavConvert.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HistoryPage.Visibility = NavHistory.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (HistoryPage.Visibility == Visibility.Visible) RefreshHistory();
    }

    // ---------- Queue ----------

    void Browse(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Multiselect = true, Filter = Lang.T("Supported files") + "|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.ico;*.webp;*.heic;*.jfif;*.pdf;*.txt;*.docx|" + Lang.T("All files") + "|*.*" };
        if (d.ShowDialog(this) == true) AddFiles(d.FileNames);
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (running != null || e.Data.GetData(DataFormats.FileDrop) is not string[] items) return;
        Show("convert");
        AddFiles(items);
    }

    public void AddFiles(IEnumerable<string> paths)
    {
        int skipped = 0;
        var files = new List<string>();
        foreach (var p in paths)
        {
            try { if (Directory.Exists(p)) files.AddRange(Directory.GetFiles(p)); else files.Add(p); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; }
        }
        foreach (var f in files)
        {
            if (queue.Any(q => string.Equals(q.Path, f, StringComparison.OrdinalIgnoreCase))) continue;
            if (!TryAdd(f, false)) skipped++;
        }
        RefreshQueue();
        Status.Text = skipped == 0 ? "" : Lang.F("{0} item(s) skipped: unsupported or unreadable.", skipped);
    }

    bool TryAdd(string path, bool temporary)
    {
        try
        {
            if (Engine.Detect(path) is not FileKind kind) return false;
            var item = new QueueItem { Path = path, Kind = kind, Temporary = temporary };
            if (kind == FileKind.Image) item.Thumb = Engine.Load(path, 96);
            queue.Add(item);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException) { return false; }
    }

    void Paste(object sender, RoutedEventArgs e)
    {
        if (!Clipboard.ContainsImage() || Clipboard.GetImage() is not BitmapSource img)
        {
            if (Clipboard.ContainsFileDropList()) { AddFiles(Clipboard.GetFileDropList().Cast<string>()); return; }
            Status.Text = Lang.T("There is no image on the clipboard."); return;
        }
        var dir = Path.Combine(Path.GetTempPath(), "ABA Convert");
        Directory.CreateDirectory(dir);
        var file = Paths.Unique(Path.Combine(dir, $"Pasted {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png"));
        // Clipboard images often arrive with an empty alpha channel, so drop it.
        Engine.SaveImage(new FormatConvertedBitmap(img, PixelFormats.Bgr32, null, 0), file, new ConvertOptions("PNG", 100, new Resize()));
        TryAdd(file, true);
        RefreshQueue();
        Status.Text = "";
    }

    static void DeleteTemporary(QueueItem q)
    {
        if (!q.Temporary) return;
        try { File.Delete(q.Path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void ClearQueue(object sender, RoutedEventArgs e)
    {
        queue.ForEach(DeleteTemporary); queue.Clear(); Status.Text = ""; RefreshQueue();
    }

    Button SmallButton(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
        if (primary) b.Style = (Style)FindResource("Primary");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A small button with three lines that opens a menu of the less common actions.</summary>
    Button OptionsButton(params (string Text, Action Click, bool Enabled)[] items)
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        foreach (var (text, click, enabled) in items)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        Button button = null!;
        button = SmallButton("\u2630", () => { menu.PlacementTarget = button; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true; });
        button.ContextMenu = menu;
        button.ToolTip = Lang.T("Options");
        System.Windows.Automation.AutomationProperties.SetName(button, Lang.T("Options"));
        return button;
    }

    async void EditShot(ShotEntry entry)
    {
        try
        {
            var picture = await ShotEdits.LoadAsync(entry);
            var editor = new ShotEditorWindow(entry, picture, settings) { Owner = this };
            editor.ShowDialog();
            if (editor.Result is not { } result) return;
            if (!ReferenceEquals(result, entry)) shots.Insert(0, result);
            SaveShots(); RefreshShots();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { MessageBox.Show(this, ex.Message, Lang.T("Edit screenshot")); }
    }

    Border Row(UIElement picture, string title, string detail, bool actionsBelow, params Button[] buttons)
    {
        var dock = new DockPanel();
        var frame = new Border { Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(8), Background = (Brush)FindResource("AccentSoft"), Child = picture, ClipToBounds = true, FlowDirection = FlowDirection.LeftToRight };
        DockPanel.SetDock(frame, Dock.Left); dock.Children.Add(frame);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in buttons) actions.Children.Add(b);
        if (!actionsBelow) { DockPanel.SetDock(actions, Dock.Right); dock.Children.Add(actions); }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = title });
        text.Children.Add(new TextBlock { Text = detail, Style = (Style)FindResource("Hint"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = detail });
        if (actionsBelow)
        {
            // History rows have many actions, so they get their own line and the file details stay readable.
            if (buttons.Length > 0) buttons[0].Margin = new Thickness(0);
            actions.Margin = new Thickness(0, 8, 0, 0);
            text.Children.Add(actions);
        }
        dock.Children.Add(text);
        return new Border { Child = dock, Padding = new Thickness(8), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Background = Brushes.White };
    }

    UIElement Label(string text) => new TextBlock { Text = text, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("Accent"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    static string Size(string path)
    {
        try { var n = new FileInfo(path).Length; return n >= 1 << 20 ? $"{n / 1048576.0:0.0} MB" : $"{Math.Max(1, n / 1024)} KB"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    void RefreshQueue()
    {
        Queue.Children.Clear();
        foreach (var q in queue)
        {
            var item = q;
            UIElement picture = item.Thumb != null
                ? new Image { Source = Engine.Apply(item.Thumb, item.Edit), Stretch = Stretch.Uniform }
                : Label(item.Kind == FileKind.Pdf ? "PDF" : item.Kind == FileKind.Word ? "DOCX" : "TXT");
            var buttons = new List<Button>();
            if (item.Kind == FileKind.Image) buttons.Add(SmallButton(Lang.T("Edit"), () => EditItem(item)));
            buttons.Add(SmallButton(Lang.T("Remove"), () => { DeleteTemporary(item); queue.Remove(item); RefreshQueue(); }));
            var detail = $"{Lang.T(item.Kind switch { FileKind.Image => "Image", FileKind.Pdf => "PDF", FileKind.Word => "Word document", _ => "Text" })}  •  {Size(item.Path)}{(item.Edit.IsEmpty ? "" : "  •  " + Lang.T("Edited"))}";
            Queue.Children.Add(Row(picture, Path.GetFileName(item.Path), detail, false, buttons.ToArray()));
        }
        Empty.Visibility = queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueScroll.Visibility = queue.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.IsEnabled = queue.Count > 0;
        RefreshOptions();
    }

    void EditItem(QueueItem item)
    {
        var editor = new EditorWindow(item.Path, item.Edit) { Owner = this };
        if (editor.ShowDialog() == true) { item.Edit = editor.Result; RefreshQueue(); }
    }

    string[] Available()
    {
        IEnumerable<string> list = Engine.AllFormats;
        foreach (var kind in queue.Select(q => q.Kind).Distinct()) list = list.Intersect(Engine.FormatsFor(kind));
        return list.Where(f => !settings.HiddenFormats.Contains(f)).ToArray();
    }

    void RefreshOptions()
    {
        OptionsCard.Visibility = queue.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var formats = Available();
        if (!formats.Contains(format) && formats.Length > 0) format = formats[0];
        Formats.Children.Clear();
        foreach (var f in formats)
        {
            var chip = new RadioButton { Content = f, Style = (Style)FindResource("Chip"), GroupName = "format", IsChecked = f == format };
            chip.Checked += (_, _) => { format = f; settings.LastFormat = f; SaveSettings(); RefreshExtras(); };
            Formats.Children.Add(chip);
        }
        if (formats.Length == 0 && queue.Count > 0)
            Formats.Children.Add(new TextBlock { Style = (Style)FindResource("Hint"), Text = Lang.T("These files share no output format. Convert them separately, or enable more formats in Settings.") });
        RefreshExtras();
    }

    void RefreshExtras()
    {
        var formats = Available();
        QualityPanel.Visibility = format is "JPG" or "PDF" ? Visibility.Visible : Visibility.Collapsed;
        Combine.Visibility = format == "PDF" && queue.Count > 1 && queue.All(q => q.Kind == FileKind.Image) ? Visibility.Visible : Visibility.Collapsed;
        ResizeBox.IsEnabled = queue.Any(q => q.Kind is FileKind.Image or FileKind.Pdf) && format != "ICO";
        ConvertButton.IsEnabled = running == null && queue.Count > 0 && formats.Contains(format);
        ConvertButton.Content = queue.Count > 1 ? Lang.F("Convert {0} files", queue.Count) : Lang.T("Convert");
        Destination.Text = settings.UseDefaultFolder ? Lang.F("Saving to {0}", settings.DefaultFolder) : Lang.T("You'll choose where to save.");
    }

    void QualityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready) return;
        QualityText.Text = $"{Quality.Value:0}%";
        settings.Quality = Quality.Value;
        SaveSettings();
    }

    // ---------- Converting ----------

    bool PickDestinations(List<ConvertItem> items, bool combine, out List<string> destinations)
    {
        destinations = new();
        var ext = "." + format.ToLowerInvariant();
        var names = combine ? new List<string> { "Combined" } : items.Select(i => Path.GetFileNameWithoutExtension(i.Path)).ToList();
        string folder;
        if (settings.UseDefaultFolder) { Directory.CreateDirectory(settings.DefaultFolder); folder = settings.DefaultFolder; }
        else if (names.Count == 1)
        {
            var save = new SaveFileDialog { FileName = names[0] + ext, DefaultExt = ext, AddExtension = true, Filter = Lang.F("{0} file", format) + $"|*{ext}", OverwritePrompt = false, Title = Lang.T("Save as (existing files are kept)") };
            if (save.ShowDialog(this) != true) return false;
            destinations.Add(save.FileName); return true;
        }
        else
        {
            var pick = new OpenFolderDialog { Title = Lang.T("Choose where to save the converted files") };
            if (pick.ShowDialog(this) != true) return false;
            folder = pick.FolderName;
        }
        destinations = names.Select(n => Path.Combine(folder, n + ext)).ToList();
        return true;
    }

    async void Convert(object sender, RoutedEventArgs e)
    {
        if (running != null || queue.Count == 0) return;
        var items = queue.Select(q => new ConvertItem(q.Path, q.Kind, q.Edit)).ToList();
        bool combine = Combine.IsVisible && Combine.IsChecked == true;
        var parts = ((string)((ComboBoxItem)ResizeBox.SelectedItem).Tag).Split(',');
        var resize = ResizeBox.IsEnabled ? new Resize(int.Parse(parts[0]), int.Parse(parts[1])) : new Resize();
        var options = new ConvertOptions(format, (int)Quality.Value, resize);
        List<string> destinations;
        try { if (!PickDestinations(items, combine, out destinations)) return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { Status.Text = Lang.F("Can't use the save folder: {0}", ex.Message); return; }

        running = new CancellationTokenSource();
        var token = running.Token;
        SetBusy(true);
        var created = new List<string>();
        var errors = new List<string>();
        int done = 0;
        Progress.Maximum = items.Count; Progress.Value = 0;
        try
        {
            if (combine)
            {
                Status.Text = Lang.T("Creating the PDF…");
                var progress = new Progress<int>(n => Progress.Value = n);
                var path = await Task.Run(() => Engine.CombinePdf(items, destinations[0], options, token, ((IProgress<int>)progress).Report));
                created.Add(path); done = items.Count;
                Record(Lang.F("{0} images", items.Count), path);
            }
            else
            {
                for (int i = 0; i < items.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var item = items[i]; var dest = destinations[i];
                    Status.Text = Lang.F("Converting {0} ({1} of {2})…", Path.GetFileName(item.Path), i + 1, items.Count);
                    try
                    {
                        var made = await Task.Run(() => Engine.ConvertAsync(item, dest, options, token));
                        foreach (var m in made) { created.Add(m); Record(item.Path, m); }
                        done++;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { errors.Add($"{Path.GetFileName(item.Path)}: {ex.Message}"); }
                    Progress.Value = i + 1;
                }
            }
            Status.Text = errors.Count == 0 ? Lang.F("Done. {0} file(s) saved.", created.Count) : Lang.F("{0} of {1} converted. {2}", done, items.Count, errors[0]);
        }
        catch (OperationCanceledException) { Status.Text = Lang.F("Cancelled. {0} file(s) saved.", created.Count); }
        catch (Exception ex) { Status.Text = Lang.F("Conversion failed: {0}", ex.Message); }
        finally
        {
            running.Dispose(); running = null;
            SetBusy(false);
            RefreshHistory();
        }
        if (settings.OpenFolderAfter && created.Count > 0) Reveal(created[0]);
    }

    void SetBusy(bool busy)
    {
        QueueScroll.IsEnabled = OptionsCard.IsEnabled = QueueButtons.IsEnabled = Empty.IsEnabled = !busy;
        CancelButton.Visibility = Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        RefreshExtras();
    }

    void Cancel(object sender, RoutedEventArgs e) => running?.Cancel();

    // ---------- History ----------

    void Record(string source, string output)
    {
        history.Insert(0, new HistoryEntry { Source = source, Output = output, Format = Path.GetExtension(output).TrimStart('.').ToUpperInvariant(), When = DateTime.Now });
        if (history.Count > 500) history.RemoveRange(500, history.Count - 500);
        SaveHistory();
    }

    void SaveHistory()
    {
        try { Store.SaveHistory(history); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status.Text = Lang.F("Couldn't save history: {0}", e.Message); }
    }

    void SearchChanged(object sender, TextChangedEventArgs e) => RefreshHistory();

    void RefreshHistory()
    {
        var q = Search.Text.Trim();
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var shown = history.Where(h => q.Length == 0 || Path.GetFileName(h.Output).Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || Path.GetFileName(h.Source).Contains(q, StringComparison.CurrentCultureIgnoreCase) || h.Format.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        HistoryList.Items.Clear();
        foreach (var h in shown)
        {
            var entry = h;
            bool exists = File.Exists(entry.Output);
            var open = SmallButton(Lang.T("Open"), () => Open(entry.Output), true);
            var reveal = SmallButton(Lang.T("Show in folder"), () => Reveal(entry.Output));
            var again = SmallButton(Lang.T("Convert again"), () => { Show("convert"); AddFiles([entry.Source]); });
            var delete = SmallButton(Lang.T("Delete file"), () => DeleteOutput(entry));
            var remove = SmallButton(Lang.T("Remove"), () => { history.Remove(entry); SaveHistory(); RefreshHistory(); });
            remove.ToolTip = Lang.T("Remove from history (keeps the file)");
            open.IsEnabled = reveal.IsEnabled = delete.IsEnabled = exists;
            again.IsEnabled = File.Exists(entry.Source);
            var detail = $"{entry.When:g}  •  {(exists ? Size(entry.Output) : Lang.T("File moved or deleted"))}  •  {Lang.F("from {0}", Path.GetFileName(entry.Source))}";
            var row = Row(Label(entry.Format), Path.GetFileName(entry.Output), detail, true, open, reveal, again, delete, remove);
            row.ToolTip = entry.Output;
            HistoryList.Items.Add(row);
        }
        HistoryEmpty.Text = shown.Count > 0 ? "" : history.Count == 0 ? Lang.T("Files you convert will appear here.") : Lang.T("Nothing matches your search.");
        ClearHistoryButton.IsEnabled = history.Count > 0;
    }

    void DeleteOutput(HistoryEntry entry)
    {
        if (MessageBox.Show(this, Lang.F("Move \"{0}\" to the Recycle Bin?", Path.GetFileName(entry.Output)), Lang.T("Delete file"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(entry.Output, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            history.Remove(entry); SaveHistory();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { MessageBox.Show(this, e.Message, Lang.T("Delete file")); }
        RefreshHistory();
    }

    void ClearHistory(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, Lang.T("Clear the whole history? Your converted files are kept."), Lang.T("Clear history"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        history.Clear(); SaveHistory(); RefreshHistory();
    }

    void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { MessageBox.Show(this, e.Message, "ABA Convert"); }
    }

    void Reveal(string file)
    {
        try { Process.Start("explorer.exe", $"/select,\"{file}\""); }
        catch (System.ComponentModel.Win32Exception e) { MessageBox.Show(this, e.Message, "ABA Convert"); }
    }

    // ---------- Screenshots ----------

    void ApplyHotkey()
    {
        var key = Hotkey.Parse(settings.ScreenshotKey) ?? Hotkey.Default;
        ShotKeyBox.Text = key.Text;
        ShotNote.Text = "";
        if (!settings.ScreenshotsEnabled) { hotkeys.Register(null); return; }
        if (!hotkeys.Register(key)) ShotNote.Text = Lang.T("That key is used by another program. Choose a different one.");
    }

    void ShotSettingChanged(object sender, RoutedEventArgs e)
    {
        settings.ScreenshotsEnabled = ShotEnabled.IsChecked == true;
        SaveSettings(); ApplyHotkey();
    }

    void CopyAsPicked(object sender, RoutedEventArgs e)
    {
        var choice = (string)((RadioButton)sender).Tag;
        settings.CopyScreenshot = choice != "none";
        if (choice != "none") settings.CopyAs = choice;
        SaveSettings();
    }

    void SaveAsPicked(object sender, RoutedEventArgs e)
    {
        settings.SaveAs = (string)((RadioButton)sender).Tag;
        SaveSettings();
    }

    bool sectionsReady;

    /// <summary>Remembers which settings sections are docked.</summary>
    void SectionToggled(object sender, RoutedEventArgs e)
    {
        if (!sectionsReady || sender is not Expander { Tag: string name } section) return;
        settings.DockedSections.Remove(name);
        if (!section.IsExpanded) settings.DockedSections.Add(name);
        SaveSettings();
    }

    /// <summary>Opens or docks every settings section (used by the two buttons and by the build's tests).</summary>
    public void SetSections(bool open) { foreach (var s in SettingsStack.Children.OfType<Expander>()) s.IsExpanded = open; }

    void OpenAllSections(object sender, RoutedEventArgs e) { foreach (var s in SettingsStack.Children.OfType<Expander>()) s.IsExpanded = true; }

    void DockAllSections(object sender, RoutedEventArgs e) { foreach (var s in SettingsStack.Children.OfType<Expander>()) s.IsExpanded = false; }

    void ChangeKey(object sender, RoutedEventArgs e)
    {
        recording = true;
        hotkeys.Register(null);
        ShotNote.Text = "";
        ShotKeyBox.Text = Lang.T("Press the new key…");
    }

    void ResetKey(object sender, RoutedEventArgs e)
    {
        recording = false;
        settings.ScreenshotKey = Hotkey.Default.Text;
        SaveSettings(); ApplyHotkey();
    }

    void StopRecording() { recording = false; ApplyHotkey(); }

    void RecordKey(object sender, KeyEventArgs e)
    {
        if (!recording) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        if (Hotkey.IsModifier(key)) return;
        var mods = Keyboard.Modifiers;
        if (key == Key.Escape && mods == ModifierKeys.None) { StopRecording(); return; }
        var chosen = new Hotkey(mods.HasFlag(ModifierKeys.Control), mods.HasFlag(ModifierKeys.Alt), mods.HasFlag(ModifierKeys.Shift), mods.HasFlag(ModifierKeys.Windows), key);
        if (!chosen.IsValid) { ShotNote.Text = Lang.T("Use Ctrl, Alt or Shift with a key, for example Ctrl+Alt+S."); return; }
        settings.ScreenshotKey = chosen.Text;
        SaveSettings();
        recording = false;
        ApplyHotkey();
    }

    void TakeShot(object sender, RoutedEventArgs e) => TakeScreenshot();

    void TraySettingChanged(object sender, RoutedEventArgs e) { settings.KeepInTray = TrayCheck.IsChecked == true; SaveSettings(); }

    void QuitApp(object sender, RoutedEventArgs e) => Quit();

    /// <summary>Really closes the app, even when it would otherwise stay in the tray.</summary>
    public void Quit() { quitting = true; Close(); }

    /// <summary>Hides this window, copies the screen, lets the person choose an area, then saves it as an image.</summary>
    public async void TakeScreenshot()
    {
        if (shooting || recording) return;
        shooting = true;
        var state = WindowState;
        bool wasVisible = IsVisible && state != WindowState.Minimized;
        try
        {
            if (wasVisible) { WindowState = WindowState.Minimized; await Task.Delay(350); }
            BitmapSource screen;
            try { screen = Capture.Screen(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            {
                if (wasVisible) WindowState = state;
                Toast.Show(Lang.T("Couldn't take the screenshot"), ex.Message, () => { });
                return;
            }
            var dpi = VisualTreeHelper.GetDpi(this);
            var selection = new SelectionWindow(screen, Capture.VirtualScreen, dpi.DpiScaleX, dpi.DpiScaleY);
            selection.ShowDialog();
            if (wasVisible) WindowState = state;
            if (selection.Result is not BitmapSource picture) return;
            var result = await Screenshots.TakeAsync(picture, settings);
            var entry = result.Entry;
            shots.Insert(0, entry);
            if (shots.Count > 500) shots.RemoveRange(500, shots.Count - 500);
            SaveShots(); RefreshShots();
            if (settings.CopyScreenshot)
            {
                try
                {
                    if (settings.CopyAs == "pdf" && result.CopyPdf != null) Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { result.CopyPdf });
                    else Clipboard.SetImage(picture);
                }
                catch (System.Runtime.InteropServices.ExternalException) { }
            }
            var shown = entry.Image.Length > 0 ? entry.Image : entry.Pdf;
            Toast.Show(Lang.T("Screenshot saved"), Lang.T("Click to open the folder"), () => Reveal(shown));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Toast.Show(Lang.T("Couldn't save the screenshot"), ex.Message, () => { });
        }
        finally { shooting = false; }
    }

    void SaveShots()
    {
        try { Store.SaveShots(shots); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status.Text = Lang.F("Couldn't save history: {0}", e.Message); }
    }

    void RefreshShots()
    {
        ShotsList.Items.Clear();
        foreach (var s in shots.Take(100))
        {
            var entry = s;
            bool pdfOnly = entry.Image.Length == 0;
            bool hasImage = File.Exists(entry.Image), hasPdf = File.Exists(entry.Pdf);
            UIElement picture;
            try { picture = hasImage ? new Image { Source = Engine.Load(entry.Image, 96), Stretch = Stretch.Uniform } : Label(pdfOnly ? "PDF" : "PNG"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException) { picture = Label("PNG"); }
            var openImage = SmallButton(Lang.T("Open image"), () => Open(entry.Image), true);
            var openPdf = hasPdf ? SmallButton(Lang.T("Open PDF"), () => Open(entry.Pdf), pdfOnly) : SmallButton(Lang.T("Make PDF"), () => MakePdf(entry));
            var edit = SmallButton(Lang.T("Edit"), () => EditShot(entry));
            var options = OptionsButton(
                (Lang.T("Show in folder"), () => Reveal(hasImage ? entry.Image : entry.Pdf), hasImage || hasPdf),
                (Lang.T("Remove from list"), () => { shots.Remove(entry); SaveShots(); RefreshShots(); }, true),
                (Lang.T("Delete file"), () => DeleteShot(entry), hasImage || hasPdf));
            openImage.IsEnabled = hasImage; openPdf.IsEnabled = hasPdf || hasImage; edit.IsEnabled = pdfOnly ? hasPdf : hasImage;
            var main = pdfOnly ? entry.Pdf : entry.Image;
            var detail = $"{entry.When:g}  •  {(File.Exists(main) ? Size(main) : Lang.T("File moved or deleted"))}";
            var row = pdfOnly
                ? Row(picture, Path.GetFileName(main), detail, true, openPdf, edit, options)
                : Row(picture, Path.GetFileName(main), detail, true, openImage, edit, openPdf, options);
            row.ToolTip = main;
            ShotsList.Items.Add(row);
        }
        ShotsEmpty.Text = shots.Count > 0 ? "" : Lang.T("Screenshots you take will appear here.");
        ClearShotsButton.IsEnabled = shots.Count > 0;
    }

    /// <summary>Makes the PDF of a screenshot and copies that PDF file to the clipboard.</summary>
    async void MakePdf(ShotEntry entry)
    {
        try
        {
            var pdf = await Screenshots.MakePdfAsync(entry, settings);
            entry.Pdf = pdf;
            SaveShots(); RefreshShots();
            bool copied = true;
            try { Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { pdf }); }
            catch (System.Runtime.InteropServices.ExternalException) { copied = false; }
            Toast.Show(Lang.T("PDF ready"), Lang.T(copied ? "Copied to the clipboard. Click to open the folder." : "Click to open the folder"), () => Reveal(pdf));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Toast.Show(Lang.T("Couldn't make the PDF"), ex.Message, () => { });
        }
    }

    void DeleteShot(ShotEntry entry)
    {
        if (MessageBox.Show(this, Lang.T("Move this screenshot and its PDF to the Recycle Bin?"), Lang.T("Delete file"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            foreach (var file in new[] { entry.Image, entry.Pdf }.Where(File.Exists))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            shots.Remove(entry); SaveShots();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { MessageBox.Show(this, e.Message, Lang.T("Delete file")); }
        RefreshShots();
    }

    void ClearShots(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, Lang.T("Clear the list? Your screenshots are kept."), Lang.T("Clear list"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        shots.Clear(); SaveShots(); RefreshShots();
    }

    void OpenShotsFolder(object sender, RoutedEventArgs e)
    {
        try { var folder = Screenshots.Folder(settings); Directory.CreateDirectory(folder); Open(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this, ex.Message, "ABA Convert"); }
    }

    // ---------- Settings ----------

    void SaveSettings()
    {
        try { Store.SaveSettings(settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status.Text = Lang.F("Couldn't save settings: {0}", e.Message); }
    }

    void SettingChanged(object sender, RoutedEventArgs e)
    {
        settings.UseDefaultFolder = UseDefault.IsChecked == true;
        settings.OpenFolderAfter = OpenAfter.IsChecked == true;
        SaveSettings(); RefreshExtras();
    }

    void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var pick = new OpenFolderDialog { Title = Lang.T("Default save location") };
        if (pick.ShowDialog(this) != true) return;
        settings.DefaultFolder = FolderBox.Text = pick.FolderName;
        SaveSettings(); RefreshExtras(); ApplyDownloadWatch();
    }

    void OpenDefaultFolder(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(settings.DefaultFolder); Open(settings.DefaultFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this, ex.Message, "ABA Convert"); }
    }

    async void CheckUpdates(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        InstallButton.Visibility = PageButton.Visibility = Visibility.Collapsed;
        UpdateText.Text = Lang.T("Checking…");
        update = await Updates.CheckAsync();
        ShowUpdate();
        UpdateButton.IsEnabled = true;
    }

    void ShowUpdate()
    {
        if (update == null) return;
        var message = update.Available ? Lang.F("Version {0} is available.", update.Latest!) : Lang.T(update.Message);
        UpdateText.Text = $"{message} ({Lang.F("Installed: {0}", Updates.Current)})";
        InstallButton.Visibility = update.Available ? Visibility.Visible : Visibility.Collapsed;
    }

    async void InstallUpdate(object sender, RoutedEventArgs e)
    {
        if (update is not { Available: true }) return;
        if (running != null) { UpdateText.Text = Lang.T("Wait for the conversion to finish first."); return; }
        UpdateButton.IsEnabled = InstallButton.IsEnabled = false;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateText.Text = Lang.F("Downloading version {0}…", update.Latest!);
        try
        {
            var file = await Updates.DownloadAsync(update, new Progress<double>(v => UpdateProgress.Value = v));
            if (running != null) throw new InvalidOperationException(Lang.T("A conversion started. Try again when it finishes."));
            UpdateText.Text = Lang.T("Restarting…");
            Updates.StartInstall(file);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateText.Text = Lang.F("Update failed: {0}", ex.Message);
            PageButton.Visibility = Visibility.Visible;
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateButton.IsEnabled = InstallButton.IsEnabled = true;
        }
    }

    void OpenDownload(object sender, RoutedEventArgs e) => Open(Updates.ReleasesPage);
}
