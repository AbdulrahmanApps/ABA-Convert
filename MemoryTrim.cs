using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace ABAConvert;

/// <summary>When the window is out of sight, hands unused memory back to Windows so the app stays small in the tray.</summary>
static class MemoryTrim
{
    [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);
    static DispatcherTimer? timer;

    public static void Soon()
    {
        timer?.Stop();
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                using var self = Process.GetCurrentProcess();
                SetProcessWorkingSetSize(self.Handle, new IntPtr(-1), new IntPtr(-1));
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        };
        timer.Start();
    }
}
