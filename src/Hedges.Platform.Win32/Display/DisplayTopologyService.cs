using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Hedges.Core.Abstractions;
using Hedges.Core.Domain;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Hedges.Platform.Win32.Display;

/// <summary>
/// Win32 IDisplayAdapter implementation supporting negative virtual monitor coordinates (FR-105),
/// Per-Monitor DPI v2 (NFR-021), auto-hide taskbar clearance (NFR-023), High Contrast / Reduced Motion (NFR-026/027),
/// and full-screen game/presentation auto-suppress via SHQueryUserNotificationState (FR-125, NFR-022).
/// </summary>
public sealed unsafe class DisplayTopologyService : IDisplayAdapter
{
    public IReadOnlyList<MonitorWorkArea> GetActiveMonitors()
    {
        var list = new List<MonitorWorkArea>();
        var autoHideEdge = DetectAutoHideTaskbarEdge();
        var handle = GCHandle.Alloc(list);

        try
        {
            PInvoke.EnumDisplayMonitors(
                HDC.Null,
                (RECT*)null,
                &MonitorEnumCallback,
                new LPARAM(GCHandle.ToIntPtr(handle)));
        }
        finally
        {
            handle.Free();
        }

        if (autoHideEdge != AutoHideTaskbarEdge.None)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].IsPrimary)
                    list[i] = list[i] with { AutoHideEdge = autoHideEdge };
            }
        }

        return list;
    }

    public string ComputeTopologyHash()
    {
        var monitors = GetActiveMonitors();
        var sb = new StringBuilder(256);
        foreach (var m in monitors.OrderBy(x => x.MonitorKey, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(m.MonitorKey).Append('|')
              .Append((int)m.VirtualLeftDip).Append(',')
              .Append((int)m.VirtualTopDip).Append('|')
              .Append((int)m.WorkWidthDip).Append('x')
              .Append((int)m.WorkHeightDip).Append('@')
              .Append((int)Math.Round(m.DpiScale * 100)).Append(';');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash)[..16];
    }

    public bool IsFullScreenGameOrPresentationActive()
    {
        QUERY_USER_NOTIFICATION_STATE state;
        if (PInvoke.SHQueryUserNotificationState(&state).Failed)
            return false;

        return state is QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
            or QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
            or QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
    }

    public bool IsBatterySaverActive() => false; // Wired via GUID_POWER_SAVING_STATUS in Host message pump.

    public bool IsHighContrastActive()
    {
        HIGHCONTRASTW hc = new() { cbSize = (uint)sizeof(HIGHCONTRASTW) };
        return PInvoke.SystemParametersInfo(
                   SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETHIGHCONTRAST,
                   hc.cbSize,
                   &hc,
                   0) &&
               (hc.dwFlags & HIGHCONTRASTW_FLAGS.HCF_HIGHCONTRASTON) != 0;
    }

    public bool IsReducedMotionEnabled()
    {
        BOOL animationsEnabled = true;
        if (!PInvoke.SystemParametersInfo(
                SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETCLIENTAREAANIMATION,
                0,
                &animationsEnabled,
                0))
        {
            return false;
        }
        return !animationsEnabled;
    }

    private static AutoHideTaskbarEdge DetectAutoHideTaskbarEdge()
    {
        APPBARDATA abd = new() { cbSize = (uint)sizeof(APPBARDATA) };
        nuint state = PInvoke.SHAppBarMessage(PInvoke.ABM_GETSTATE, &abd);
        if ((state & PInvoke.ABS_AUTOHIDE) == 0)
            return AutoHideTaskbarEdge.None;

        if (PInvoke.SHAppBarMessage(PInvoke.ABM_GETTASKBARPOS, &abd) == 0)
            return AutoHideTaskbarEdge.Bottom;

        return abd.uEdge switch
        {
            PInvoke.ABE_LEFT => AutoHideTaskbarEdge.Left,
            PInvoke.ABE_TOP => AutoHideTaskbarEdge.Top,
            PInvoke.ABE_RIGHT => AutoHideTaskbarEdge.Right,
            _ => AutoHideTaskbarEdge.Bottom
        };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static BOOL MonitorEnumCallback(HMONITOR hMonitor, HDC hdc, RECT* lprcMonitor, LPARAM dwData)
    {
        var list = (List<MonitorWorkArea>)GCHandle.FromIntPtr(dwData.Value).Target!;
        MONITORINFOEXW info = default;
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);

        if (PInvoke.GetMonitorInfo(hMonitor, (MONITORINFO*)&info))
        {
            uint dpiX = 96, dpiY = 96;
            _ = PInvoke.GetDpiForMonitor(hMonitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, &dpiX, &dpiY);
            double scale = dpiX > 0 ? dpiX / 96.0 : 1.0;

            var work = info.monitorInfo.rcWork;
            string deviceName = info.szDevice.ToString();
            bool isPrimary = (info.monitorInfo.dwFlags & PInvoke.MONITORINFOF_PRIMARY) != 0;

            list.Add(new MonitorWorkArea(
                MonitorKey: string.IsNullOrWhiteSpace(deviceName) ? $"mon-{list.Count}" : deviceName,
                VirtualLeftDip: work.left / scale,
                VirtualTopDip: work.top / scale,
                WorkWidthDip: (work.right - work.left) / scale,
                WorkHeightDip: (work.bottom - work.top) / scale,
                DpiScale: scale,
                IsPrimary: isPrimary));
        }

        return true;
    }
}
