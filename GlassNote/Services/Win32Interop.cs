using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using SkiaSharp;

namespace GlassNote.Services;

internal static class Win32Interop
{
    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_NOREPEAT = 0x4000;
    public const uint VK_N = 0x4E;
    public const int WM_HOTKEY = 0x0312;

    private const uint SPI_GETDESKWALLPAPER = 0x0073;
    private const int GWL_EXSTYLE = -20;
    private const nint WS_EX_TOOLWINDOW = 0x00000080;
    private const nint WS_EX_APPWINDOW = 0x00040000;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private const int SRCCOPY = 0x00CC0020;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

    private const uint CF_DIB = 8;
    private const uint CF_DIBV5 = 17;

    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL = 11;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        public ulong raw0, raw1, raw2, raw3, raw4, raw5; // 48 bytes union payload
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public int type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_SDR_WHITE_LEVEL
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint SDRWhiteLevel; // 1000 = 80 nits, 3000 = 240 nits, etc.
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SDR_WHITE_LEVEL requestPacket);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

    private const uint LWA_ALPHA = 0x02;
    private const nint WS_EX_LAYERED = 0x00080000;
    private const nint WS_EX_TRANSPARENT = 0x00000020;

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private const int DWMWA_NCRENDERING_POLICY = 2;
    private const int DWMNCRP_DISABLED = 1;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

    /// <summary>
    /// Ultra-fast direct HWND move without z-order, size, or activation churn.
    /// Used inside VSync RequestAnimationFrame to lock window motion 1:1 with glass refraction!
    /// </summary>
    public static void MoveWindowFast(IntPtr hwnd, int x, int y)
    {
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Removes Windows 11's ghost 1px DWM border and rectangular window shadow on transparent floating glass windows.
    /// </summary>
    public static void DisableDwmWindowFrame(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int ncrp = DWMNCRP_DISABLED;
            DwmSetWindowAttribute(hwnd, DWMWA_NCRENDERING_POLICY, ref ncrp, sizeof(int));
            int corner = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            int borderNone = DWMWA_COLOR_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderNone, sizeof(int));
        }
        catch { }
    }

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, StringBuilder pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowLongPtr(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFO pbmi,
        uint iUsage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint dwOffset);

    [DllImport("gdi32.dll")]
    internal static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BitBlt(
        IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest,
        IntPtr hdcSrc, int xSrc, int ySrc, int rop);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr hMem);

    public static RECT GetVirtualScreenRect()
    {
        int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        return new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
    }

    /// <summary>
    /// Queries Windows' exact HDR SDR-white-level scale (scRGB white = return value; 1.0 = 80 nits, 3.0 = 240 nits)
    /// for the specified GDI display device (e.g. "\\.\DISPLAY1").
    /// </summary>
    public static float GetMonitorSdrWhiteScale(string? gdiDeviceName)
    {
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0
                || pathCount == 0)
                return 2.5f;

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
                return 2.5f;

            for (int i = 0; i < pathCount; i++)
            {
                var srcName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = paths[i].sourceInfo.adapterId,
                        id = paths[i].sourceInfo.id
                    }
                };

                if (DisplayConfigGetDeviceInfo(ref srcName) != 0)
                    continue;

                if (!string.IsNullOrEmpty(gdiDeviceName) &&
                    !string.Equals(srcName.viewGdiDeviceName, gdiDeviceName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var white = new DISPLAYCONFIG_SDR_WHITE_LEVEL
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SDR_WHITE_LEVEL>(),
                        adapterId = paths[i].targetInfo.adapterId,
                        id = paths[i].targetInfo.id
                    }
                };

                if (DisplayConfigGetDeviceInfo(ref white) == 0 && white.SDRWhiteLevel >= 1000 && white.SDRWhiteLevel <= 10000)
                    return white.SDRWhiteLevel / 1000.0f;
            }
        }
        catch { }

        return 2.5f;
    }

    /// <summary>
    /// Returns the exact Win32 physical screen rect of a top-level HWND (canonical source of truth
    /// at fractional DPI scales like 125%/150%/175% where Width*RenderScaling can drift by +/-1px).
    /// </summary>
    public static bool TryGetWindowPhysicalRect(IntPtr hwnd, out Avalonia.PixelRect rect)
    {
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT rc) && rc.Width > 0 && rc.Height > 0)
        {
            rect = new Avalonia.PixelRect(rc.Left, rc.Top, rc.Width, rc.Height);
            return true;
        }
        rect = default;
        return false;
    }

    /// <summary>
    /// Returns DWMWA_EXTENDED_FRAME_BOUNDS — the exact visible frame rect excluding invisible Win11 resize borders,
    /// matching Windows.Graphics.Capture's GraphicsCaptureItem.Size 1:1 (0.0px offset!).
    /// </summary>
    public static bool TryGetWindowExtendedFrameBounds(IntPtr hwnd, out Avalonia.PixelRect rect)
    {
        if (hwnd != IntPtr.Zero)
        {
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT rc, Marshal.SizeOf<RECT>()) == 0
                && rc.Width > 0 && rc.Height > 0)
            {
                rect = new Avalonia.PixelRect(rc.Left, rc.Top, rc.Width, rc.Height);
                return true;
            }
            return TryGetWindowPhysicalRect(hwnd, out rect);
        }
        rect = default;
        return false;
    }

    /// <summary>
    /// Collects visible external top-level windows strictly BELOW <paramref name="noteHwnd"/> in Z-order
    /// that intersect <paramref name="noteRect"/>, returned in BOTTOM-TO-TOP paint order for WGC FP16 compositing.
    /// </summary>
    public static System.Collections.Generic.List<(IntPtr Hwnd, Avalonia.PixelRect ExtBounds)> CollectBelowIntersectingWindows(
        IntPtr noteHwnd,
        Avalonia.PixelRect noteRect,
        int maxWindows = 6)
    {
        var topToBottom = new System.Collections.Generic.List<(IntPtr Hwnd, Avalonia.PixelRect ExtBounds)>(maxWindows);
        if (noteHwnd == IntPtr.Zero || noteRect.Width <= 0 || noteRect.Height <= 0)
            return topToBottom;

        uint currentPid = (uint)Environment.ProcessId;
        bool passedNote = false;
        var clsBuf = new StringBuilder(64);

        EnumWindows((hwnd, _) =>
        {
            if (!passedNote)
            {
                if (hwnd == noteHwnd)
                    passedNote = true;
                return true;
            }

            if (topToBottom.Count >= maxWindows)
                return false;

            if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
                return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == currentPid)
                return true;

            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            nint exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_LAYERED) != 0 &&
                GetLayeredWindowAttributes(hwnd, out uint _, out byte alpha, out uint flags) &&
                (flags & LWA_ALPHA) != 0 && alpha == 0)
            {
                return true;
            }

            clsBuf.Clear();
            if (GetClassName(hwnd, clsBuf, clsBuf.Capacity) > 0)
            {
                string cls = clsBuf.ToString();
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow")
                    return true;
            }

            if (!TryGetWindowExtendedFrameBounds(hwnd, out var extBounds))
                return true;

            if (extBounds.Intersects(noteRect))
                topToBottom.Add((hwnd, extBounds));

            return true;
        }, IntPtr.Zero);

        // Reverse to bottom-to-top paint order
        topToBottom.Reverse();
        return topToBottom;
    }

    internal static NoteLayers.Layer[] ReadNoteStack(
        System.Collections.Generic.List<(IntPtr Hwnd, Avalonia.PixelRect Bounds)> notes)
    {
        if (notes.Count < 2) return Array.Empty<NoteLayers.Layer>();
        var layers = new System.Collections.Generic.List<NoteLayers.Layer>();
        int found = 0;
        int lastNote = -1;
        var cls = new StringBuilder(64);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) ||
                (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
                return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId)
            {
                foreach (var note in notes)
                {
                    if (note.Hwnd != hwnd) continue;
                    lastNote = layers.Count;
                    layers.Add(new(hwnd, note.Bounds, true));
                    found++;
                    break;
                }
                return found < notes.Count;
            }
            if (found == 0 || !TryGetWindowExtendedFrameBounds(hwnd, out var rect)) return true;
            if ((GetWindowLongPtr(hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0 &&
                GetLayeredWindowAttributes(hwnd, out uint _, out byte alpha, out uint flags) &&
                (flags & LWA_ALPHA) != 0 && alpha == 0) return true;
            cls.Clear();
            if (GetClassName(hwnd, cls, cls.Capacity) > 0 &&
                cls.ToString() is "Progman" or "WorkerW") return true;
            foreach (var note in notes)
            {
                if (!rect.Intersects(note.Bounds)) continue;
                layers.Add(new(hwnd, rect, false));
                break;
            }
            return true;
        }, IntPtr.Zero);
        if (found < 2) return Array.Empty<NoteLayers.Layer>();
        layers.RemoveRange(lastNote + 1, layers.Count - lastNote - 1);
        return layers.ToArray();
    }

    public static void ApplyStickyWindowStyle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            nint ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            ex |= WS_EX_TOOLWINDOW;
            ex &= ~WS_EX_APPWINDOW;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, ex);
        }
        catch { }
    }

    /// <summary>
    /// Walks top-level windows strictly in top-to-bottom Z-order (EnumWindows) and collects visible
    /// external windows that lie strictly ABOVE every GlassNote window they overlap (with blur margin).
    /// Excluding those upper occluders in MagSetWindowFilterList ensures a GlassNote window ONLY ever
    /// refracts what is physically BEHIND it — dragging an upper app across the note produces 0.0px ghosting!
    /// </summary>
    public static IntPtr[] BuildExcludeListWithUpperOccluders(
        IntPtr[] ownNoteHwnds,
        System.Collections.Generic.List<(IntPtr Hwnd, Avalonia.PixelRect Bounds)> trackedNotes,
        int maxTotal = 25)
    {
        if (ownNoteHwnds.Length == 0)
            return Array.Empty<IntPtr>();

        var result = new System.Collections.Generic.List<IntPtr>(Math.Min(maxTotal, ownNoteHwnds.Length + 8));
        var ownSet = new System.Collections.Generic.HashSet<IntPtr>();
        for (int i = 0; i < ownNoteHwnds.Length && result.Count < maxTotal; i++)
        {
            IntPtr h = ownNoteHwnds[i];
            if (h != IntPtr.Zero && ownSet.Add(h))
                result.Add(h);
        }

        if (trackedNotes.Count == 0 || result.Count >= maxTotal)
            return result.ToArray();

        // Keep only currently live, visible, non-cloaked GlassNote windows (virtual-desktop safe)
        var liveNotes = new System.Collections.Generic.List<(IntPtr Hwnd, Avalonia.PixelRect Bounds)>(trackedNotes.Count);
        for (int i = 0; i < trackedNotes.Count; i++)
        {
            var n = trackedNotes[i];
            if (n.Hwnd == IntPtr.Zero || !IsWindow(n.Hwnd) || !IsWindowVisible(n.Hwnd))
                continue;
            if (DwmGetWindowAttribute(n.Hwnd, DWMWA_CLOAKED, out int noteCloaked, sizeof(int)) == 0 && noteCloaked != 0)
                continue;
            liveNotes.Add(n);
        }
        if (liveNotes.Count == 0)
            return result.ToArray();

        uint currentPid = (uint)Environment.ProcessId;
        var seenNotes = new System.Collections.Generic.HashSet<IntPtr>();
        int remainingNotes = liveNotes.Count;
        const int margin = 12;
        var clsBuf = new StringBuilder(64);

        EnumWindows((hwnd, _) =>
        {
            if (remainingNotes <= 0 || result.Count >= maxTotal)
                return false;

            if (ownSet.Contains(hwnd))
            {
                if (seenNotes.Add(hwnd))
                {
                    for (int i = 0; i < liveNotes.Count; i++)
                    {
                        if (liveNotes[i].Hwnd == hwnd)
                        {
                            remainingNotes--;
                            break;
                        }
                    }
                }
                return remainingNotes > 0;
            }

            if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
                return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == currentPid)
                return true;

            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            // Skip invisible 0-alpha layered click-through system overlays (IME/NVIDIA/PowerToys)
            // so they never waste the 25-HWND MagSetWindowFilterList budget!
            nint exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_LAYERED) != 0 &&
                GetLayeredWindowAttributes(hwnd, out uint _, out byte alpha, out uint flags) &&
                (flags & LWA_ALPHA) != 0 && alpha == 0)
            {
                return true;
            }

            if (!GetWindowRect(hwnd, out RECT rc) || rc.Width <= 0 || rc.Height <= 0)
                return true;

            // Never exclude desktop wallpaper / shell chrome
            clsBuf.Clear();
            if (GetClassName(hwnd, clsBuf, clsBuf.Capacity) > 0)
            {
                string cls = clsBuf.ToString();
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                    return true;
            }

            bool intersectsAny = false;
            bool belowAnyIntersectingNote = false;
            for (int i = 0; i < liveNotes.Count; i++)
            {
                var n = liveNotes[i];
                int nl = n.Bounds.X - margin;
                int nt = n.Bounds.Y - margin;
                int nr = n.Bounds.Right + margin;
                int nb = n.Bounds.Bottom + margin;
                if (rc.Left < nr && rc.Right > nl && rc.Top < nb && rc.Bottom > nt)
                {
                    intersectsAny = true;
                    if (seenNotes.Contains(n.Hwnd))
                    {
                        // This external window is BELOW an intersecting GlassNote window -> MUST stay visible in backdrop!
                        belowAnyIntersectingNote = true;
                        break;
                    }
                }
            }

            if (intersectsAny && !belowAnyIntersectingNote)
            {
                result.Add(hwnd);
            }

            return true;
        }, IntPtr.Zero);

        return result.ToArray();
    }

    public static string? GetCurrentWallpaperPath()
    {
        try
        {
            var sb = new StringBuilder(512);
            if (SystemParametersInfo(SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
            {
                string path = sb.ToString().TrimEnd('\0');
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    return path;
            }
        }
        catch { }

        try
        {
            string transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            if (File.Exists(transcoded)) return transcoded;
        }
        catch { }

        return null;
    }

    /// <summary>
    /// Fast 64-bit word alpha-opaque copy (8 bytes = 2 pixels per instruction, ~5x faster than scalar byte loop).
    /// </summary>
    internal static unsafe void CopyWithOpaqueAlpha(byte* src, byte* dst, int byteCount)
    {
        const ulong alphaMask = 0xFF000000FF000000UL;
        int qwords = byteCount >> 3;
        ulong* s64 = (ulong*)src;
        ulong* d64 = (ulong*)dst;
        for (int i = 0; i < qwords; i++)
            d64[i] = s64[i] | alphaMask;

        int rem = qwords << 3;
        for (int i = rem; i < byteCount; i += 4)
        {
            dst[i] = src[i];
            dst[i + 1] = src[i + 1];
            dst[i + 2] = src[i + 2];
            dst[i + 3] = 255;
        }
    }

    /// <summary>
    /// Persistent-DIB GDI capturer that reuses a single kernel DIBSection & compatible DC across calls
    /// (zero 14.7MB kernel allocation churn per frame).
    /// </summary>
    internal sealed unsafe class ReusableGdiCapturer : IDisposable
    {
        private IntPtr _memDc;
        private IntPtr _hBitmap;
        private IntPtr _oldObj;
        private IntPtr _bitsPtr;
        private int _width;
        private int _height;

        private bool EnsureSurface(IntPtr screenDc, int width, int height)
        {
            if (_hBitmap != IntPtr.Zero && _width == width && _height == height)
                return true;

            ReleaseSurface();
            _memDc = CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero) return false;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB
                }
            };

            _hBitmap = CreateDIBSection(_memDc, ref bmi, DIB_RGB_COLORS, out _bitsPtr, IntPtr.Zero, 0);
            if (_hBitmap == IntPtr.Zero || _bitsPtr == IntPtr.Zero)
            {
                ReleaseSurface();
                return false;
            }

            _oldObj = SelectObject(_memDc, _hBitmap);
            _width = width;
            _height = height;
            return true;
        }

        public bool CaptureInto(int x, int y, int width, int height, byte[] destBuffer, out bool pixelsChanged)
        {
            pixelsChanged = false;
            int byteCount = width * height * 4;
            if (width <= 0 || height <= 0 || destBuffer.Length < byteCount)
                return false;

            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return false;
            try
            {
                if (!EnsureSurface(screenDc, width, height))
                    return false;

                if (!BitBlt(_memDc, 0, 0, width, height, screenDc, x, y, SRCCOPY))
                    return false;

                fixed (byte* dst = destBuffer)
                {
                    byte* src = (byte*)_bitsPtr;
                    pixelsChanged = HasRawBufferChanged(src, dst, width, height);
                    if (pixelsChanged)
                        CopyWithOpaqueAlpha(src, dst, byteCount);
                }
                return true;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void ReleaseSurface()
        {
            if (_oldObj != IntPtr.Zero && _memDc != IntPtr.Zero) SelectObject(_memDc, _oldObj);
            if (_hBitmap != IntPtr.Zero) DeleteObject(_hBitmap);
            if (_memDc != IntPtr.Zero) DeleteDC(_memDc);
            _oldObj = IntPtr.Zero;
            _hBitmap = IntPtr.Zero;
            _memDc = IntPtr.Zero;
            _bitsPtr = IntPtr.Zero;
            _width = 0;
            _height = 0;
        }

        public void Dispose() => ReleaseSurface();
    }

    public static unsafe bool CaptureScreenRegionBgra(int x, int y, int width, int height, byte[] destBuffer)
    {
        using var cap = new ReusableGdiCapturer();
        return cap.CaptureInto(x, y, width, height, destBuffer, out _);
    }

    private static unsafe bool HasRawBufferChanged(byte* a, byte* b, int width, int height)
    {
        int stride = width * 4;
        for (int y = 0; y < height; y += 16)
        {
            byte* ra = a + (long)y * stride;
            byte* rb = b + (long)y * stride;
            for (int x = 0; x < width; x += 16)
            {
                int off = x * 4;
                if (ra[off] != rb[off] || ra[off + 1] != rb[off + 1] || ra[off + 2] != rb[off + 2])
                    return true;
            }
        }
        return false;
    }

    public static byte[]? TryGetClipboardImagePng()
    {
        uint cfPng = RegisterClipboardFormat("PNG");
        bool hasPng = cfPng != 0 && IsClipboardFormatAvailable(cfPng);
        bool hasDib = IsClipboardFormatAvailable(CF_DIB) || IsClipboardFormatAvailable(CF_DIBV5);
        if (!hasPng && !hasDib) return null;

        if (!OpenClipboard(IntPtr.Zero)) return null;
        try
        {
            if (hasPng)
            {
                IntPtr hMem = GetClipboardData(cfPng);
                if (hMem != IntPtr.Zero)
                {
                    IntPtr ptr = GlobalLock(hMem);
                    if (ptr != IntPtr.Zero)
                    {
                        try
                        {
                            int size = (int)GlobalSize(hMem);
                            if (size > 16)
                            {
                                var bytes = new byte[size];
                                Marshal.Copy(ptr, bytes, 0, size);
                                using var test = SKBitmap.Decode(bytes);
                                if (test is not null && test.Width > 0 && test.Height > 0)
                                    return bytes;
                            }
                        }
                        finally { GlobalUnlock(hMem); }
                    }
                }
            }

            uint dibFmt = IsClipboardFormatAvailable(CF_DIB) ? CF_DIB : CF_DIBV5;
            IntPtr hDib = GetClipboardData(dibFmt);
            if (hDib != IntPtr.Zero)
            {
                IntPtr ptr = GlobalLock(hDib);
                if (ptr != IntPtr.Zero)
                {
                    try
                    {
                        int dibSize = (int)GlobalSize(hDib);
                        if (dibSize < 40) return null;

                        var dib = new byte[dibSize];
                        Marshal.Copy(ptr, dib, 0, dibSize);

                        int headerSize = BitConverter.ToInt32(dib, 0);
                        int bitCount = BitConverter.ToUInt16(dib, 14);
                        int compression = BitConverter.ToInt32(dib, 16);
                        int clrUsed = BitConverter.ToInt32(dib, 32);

                        int paletteBytes = 0;
                        if (bitCount <= 8)
                            paletteBytes = (clrUsed > 0 ? clrUsed : (1 << bitCount)) * 4;
                        else if (compression == 3 && headerSize == 40)
                            paletteBytes = 12;

                        int pixelOffset = 14 + headerSize + paletteBytes;
                        var bmp = new byte[14 + dibSize];
                        bmp[0] = (byte)'B';
                        bmp[1] = (byte)'M';
                        BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
                        BitConverter.GetBytes(pixelOffset).CopyTo(bmp, 10);
                        Buffer.BlockCopy(dib, 0, bmp, 14, dibSize);

                        using var decoded = SKBitmap.Decode(bmp);
                        if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0)
                            return null;
                        using var img = SKImage.FromBitmap(decoded);
                        using var png = img.Encode(SKEncodedImageFormat.Png, 95);
                        return png.ToArray();
                    }
                    finally { GlobalUnlock(hDib); }
                }
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseClipboard();
        }
        return null;
    }

    public static void SetAutoStart(bool enable)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            if (enable)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                    key.SetValue("GlassNote", $"\"{exePath}\" --tray");
            }
            else
            {
                key.DeleteValue("GlassNote", throwOnMissingValue: false);
            }
        }
        catch { }
    }

    public static bool IsAutoStartEnabled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: false);
            return key?.GetValue("GlassNote") is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }
}
