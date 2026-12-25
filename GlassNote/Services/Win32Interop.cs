using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using SkiaSharp;

namespace GlassNote.Services;

internal static class Win32Interop
{
    public const uint WDA_NONE = 0x00000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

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

    private const int SRCCOPY = 0x00CC0020;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

    private const uint CF_DIB = 8;
    private const uint CF_DIBV5 = 17;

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
    private struct BITMAPINFOHEADER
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
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    private const int DWMWA_NCRENDERING_POLICY = 2;
    private const int DWMNCRP_DISABLED = 1;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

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
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFO pbmi,
        uint iUsage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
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

    [DllImport("user32.dll")]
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

    public static bool SetExcludeFromCapture(IntPtr hwnd, bool exclude)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            return SetWindowDisplayAffinity(hwnd, exclude ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Hides individual sticky note windows from Alt+Tab clutter while keeping them on the desktop.
    /// </summary>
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
        catch
        {
            // Ignore on unsupported platforms
        }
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
    /// Captures a screen region in BGRA32 (top-down) via GDI BitBlt.
    /// Automatically excludes all windows marked with WDA_EXCLUDEFROMCAPTURE!
    /// </summary>
    public static unsafe bool CaptureScreenRegionBgra(int x, int y, int width, int height, byte[] destBuffer)
    {
        if (width <= 0 || height <= 0 || destBuffer.Length < width * height * 4)
            return false;

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;

        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return false;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB
                }
            };

            hBitmap = CreateDIBSection(memDc, ref bmi, DIB_RGB_COLORS, out IntPtr bitsPtr, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bitsPtr == IntPtr.Zero) return false;

            oldObj = SelectObject(memDc, hBitmap);
            if (!BitBlt(memDc, 0, 0, width, height, screenDc, x, y, SRCCOPY))
                return false;

            int byteCount = width * height * 4;
            fixed (byte* dst = destBuffer)
            {
                Buffer.MemoryCopy((void*)bitsPtr, dst, destBuffer.Length, byteCount);
                // Force opaque alpha channel (GDI BitBlt often leaves alpha = 0 on Windows)
                byte* p = dst + 3;
                byte* end = dst + byteCount;
                while (p < end)
                {
                    *p = 255;
                    p += 4;
                }
            }
            return true;
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// Extracts an image from the Windows clipboard (supports PNG, Win+Shift+S, WeChat/Snipaste CF_DIB/CF_DIBV5)
    /// and returns PNG bytes ready to persist.
    /// </summary>
    public static byte[]? TryGetClipboardImagePng()
    {
        uint cfPng = RegisterClipboardFormat("PNG");
        bool hasPng = cfPng != 0 && IsClipboardFormatAvailable(cfPng);
        bool hasDib = IsClipboardFormatAvailable(CF_DIB) || IsClipboardFormatAvailable(CF_DIBV5);
        if (!hasPng && !hasDib) return null;

        if (!OpenClipboard(IntPtr.Zero)) return null;
        try
        {
            // 1. Prefer lossless PNG format directly if present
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

            // 2. Fallback: CF_DIB -> prepend 14-byte BITMAPFILEHEADER and decode with SkiaSharp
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
                        else if (compression == 3 && headerSize == 40) // BI_BITFIELDS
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

    /// <summary>
    /// Detects whether any connected monitor has Windows HDR enabled.
    /// Legacy 8-bit DXGI DuplicateOutput clips HDR scRGB frames to overexposed yellow/white,
    /// whereas DWM GDI BitBlt applies Windows' official HDR->SDR tone mapping accurately.
    /// </summary>
    public static bool IsWindowsHdrEnabled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers\MonitorDataStore", writable: false);
            if (root is null) return false;
            foreach (string subName in root.GetSubKeyNames())
            {
                using var sub = root.OpenSubKey(subName, writable: false);
                if (sub?.GetValue("HDREnabled") is int v && v == 1)
                    return true;
            }
        }
        catch { }
        return false;
    }

    public static unsafe bool HasBufferChanged(byte[] a, byte[] b, int width, int height)
    {
        if (a.Length != b.Length || a.Length < width * height * 4) return true;
        int stride = width * 4;
        fixed (byte* pa = a)
        fixed (byte* pb = b)
        {
            for (int y = 0; y < height; y += 16)
            {
                byte* ra = pa + (long)y * stride;
                byte* rb = pb + (long)y * stride;
                for (int x = 0; x < width; x += 16)
                {
                    int off = x * 4;
                    if (ra[off] != rb[off] || ra[off + 1] != rb[off + 1] || ra[off + 2] != rb[off + 2])
                        return true;
                }
            }
        }
        return false;
    }
}
