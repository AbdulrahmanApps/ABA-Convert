using System.Windows;
using Forms = System.Windows.Forms;

namespace ABAConvert;

/// <summary>The icon by the clock. Click it to open the window; its menu opens or quits the app.</summary>
sealed class Tray : IDisposable
{
    readonly Forms.NotifyIcon icon;
    readonly Forms.ToolStripMenuItem open = new(), quit = new();

    public Tray(Action openWindow, Action quitApp)
    {
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico")).Stream;
        var menu = new Forms.ContextMenuStrip();
        open.Click += (_, _) => openWindow();
        quit.Click += (_, _) => quitApp();
        menu.Items.Add(open); menu.Items.Add(quit);
        icon = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize), Text = "ABA Convert", ContextMenuStrip = menu, Visible = true };
        icon.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Left) openWindow(); };
        Retitle();
    }

    /// <summary>Uses the language that is on now.</summary>
    public void Retitle()
    {
        open.Text = Lang.T("Open ABA Convert");
        quit.Text = Lang.T("Quit ABA Convert");
    }

    public void Balloon(string title, string text) => icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.Info);

    public void Dispose() { icon.Visible = false; icon.Dispose(); }
}
