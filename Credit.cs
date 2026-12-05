using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace ABAConvert;

/// <summary>The author credit is built in code and compiled into the exe; no setting or file can change it.</summary>
internal static class Credit
{
    private const string Author = "Made by Abdulrahman Apps (ABA), ";
    private const string LinkText = "GitHub";
    private const string Address = "https://github.com/AbdulrahmanApps";

    public static TextBlock Create()
    {
        var link = new Hyperlink(new Run(LinkText)) { Foreground = new SolidColorBrush(Color.FromRgb(0x0A, 0x7C, 0xF0)), ToolTip = Address };
        link.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(Address) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { MessageBox.Show(Address, "GitHub"); }
        };
        var text = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4), HorizontalAlignment = HorizontalAlignment.Center };
        text.Inlines.Add(new Run(Author));
        text.Inlines.Add(link);
        return text;
    }

    public static bool IsOn(Panel panel) => panel.Children.OfType<TextBlock>().Any(t =>
        new TextRange(t.ContentStart, t.ContentEnd).Text.Contains(Author) && t.Inlines.OfType<Hyperlink>().Any());
}
