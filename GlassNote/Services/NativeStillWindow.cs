using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using static GlassNote.Services.Win32Interop;

namespace GlassNote.Services;

// Static handoff only. Drag frames still use AtomicDragProxy and DirectComposition.
internal sealed class NativeStillWindow : IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(nint hwnd, nint dest, ref POINT at, ref POINT size,
        nint src, ref POINT origin, uint key, ref uint blend, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    internal nint Handle { get; private set; }
    internal PixelRect Bounds { get; private set; }

    internal NativeStillWindow()
    {
        const uint layered = 0x80000, noActivate = 0x8000000, tool = 0x80, popup = 0x80000000;
        Handle = CreateWindowExW(layered | noActivate | tool, "STATIC", "GlassNote", popup,
            0, 0, 1, 1, 0, 0, 0, 0);
        if (Handle == 0) throw new Win32Exception();
        DisableDwmWindowFrame(Handle);
    }

    internal void Present(PixelRect bounds, byte[] premultipliedBgra)
    {
        int w = bounds.Width, h = bounds.Height;
        if (w <= 0 || h <= 0 || checked(w * h * 4) != premultipliedBgra.Length)
            throw new ArgumentException("Invalid still frame");
        var info = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32
            }
        };
        var dc = CreateCompatibleDC(0);
        if (dc == 0) throw new Win32Exception();
        nint dib = 0, old = 0;
        try
        {
            dib = CreateDIBSection(dc, ref info, 0, out var pixels, 0, 0);
            if (dib == 0 || pixels == 0) throw new Win32Exception();
            Marshal.Copy(premultipliedBgra, 0, pixels, premultipliedBgra.Length);
            old = SelectObject(dc, dib);
            if (old == 0 || old == -1) throw new Win32Exception();
            var dst = new POINT { X = bounds.X, Y = bounds.Y };
            var size = new POINT { X = w, Y = h };
            POINT origin = default;
            uint blend = 0x01ff0000; // AC_SRC_OVER, opacity 255, AC_SRC_ALPHA
            if (!UpdateLayeredWindow(Handle, 0, ref dst, ref size, dc, ref origin, 0, ref blend, 2))
                throw new Win32Exception();
            Bounds = bounds;
            ShowWindow(Handle, 4);
        }
        finally
        {
            if (old != 0 && old != -1) SelectObject(dc, old);
            if (dib != 0) DeleteObject(dib);
            DeleteDC(dc);
        }
    }

    public void Dispose()
    {
        if (Handle != 0) DestroyWindow(Handle);
        Handle = 0;
    }
}
