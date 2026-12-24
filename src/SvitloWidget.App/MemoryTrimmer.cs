using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace SvitloWidget.App;

/// <summary>
/// Keeps the resident memory of the always-on tray app small: shortly after startup, every few minutes and
/// after the settings window closes it compacts the GC heap and asks Windows to trim the working set.
/// </summary>
internal static class MemoryTrimmer
{
    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    private static DispatcherTimer? _timer;
    private static DispatcherTimer? _onDemandTimer;

    public static void Start()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
        _timer.Tick += (_, _) =>
        {
            _ = Task.Run(Trim);
            _timer!.Interval = TimeSpan.FromMinutes(5);
        };
        _timer.Start();
    }

    /// <summary>Debounced trim, e.g. right after a window was closed.</summary>
    public static void RequestTrim()
    {
        _onDemandTimer ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _onDemandTimer.Tick -= OnDemandTick;
        _onDemandTimer.Tick += OnDemandTick;
        _onDemandTimer.Stop();
        _onDemandTimer.Start();
    }

    private static void OnDemandTick(object? sender, EventArgs e)
    {
        _onDemandTimer?.Stop();
        _ = Task.Run(Trim);
    }

    private static void Trim()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            using var process = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(process.Handle, new IntPtr(-1), new IntPtr(-1));
        }
        catch
        {
            // Best effort only.
        }
    }
}
