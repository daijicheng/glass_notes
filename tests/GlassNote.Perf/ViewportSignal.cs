using System;
using Avalonia;
using GlassNote.Services;

// Never supply these 8-bit pixels to the Lens renderer. An event only wakes
// the HDR producer, which owns the authoritative contents of the viewport.
internal sealed class ViewportSignal : IDisposable
{
    private readonly MagDesktopCapturer mag = new();
    private readonly PixelRect rect;
    private readonly nint hwnd;
    private readonly byte[] scratch;

    internal ViewportSignal(nint hwnd, PixelRect rect)
    {
        this.hwnd = hwnd;
        this.rect = rect;
        scratch = new byte[checked(rect.Width * rect.Height * 4)];
        try
        {
            if (!mag.Initialize(rect.Width, rect.Height) || !mag.UpdateExcludedWindows([hwnd]))
                throw new InvalidOperationException("No viewport signal");
            Changed(true);
        }
        catch
        {
            mag.Dispose();
            throw;
        }
    }

    internal bool Changed(bool prime = false)
    {
        if (!mag.CaptureWindowRegion(hwnd, rect.X, rect.Y, rect.Width, rect.Height,
                scratch, rect.X, rect.Y, rect.Width, rect.Height, false, out var changed, baselineOnly: prime))
            throw new InvalidOperationException("Viewport signal lost");
        return changed;
    }

    public void Dispose() => mag.Dispose();
}
