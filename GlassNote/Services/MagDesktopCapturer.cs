using System;
using System.Runtime.InteropServices;

namespace GlassNote.Services;

/// <summary>
/// Conflict-free DWM screen capturer powered by Windows Magnification API (MagSetWindowFilterList).
/// - Excludes GlassNote HWNDs + any upper Z-order occluding windows ONLY from our own sampler
///   (NEVER touches WDA_EXCLUDEFROMCAPTURE).
/// - Maintains an independent 8-bit baseline fingerprint of the tracked note region so that when
///   a note is dragged onto an HDR photo/app (already captured with hue-preserving 16-bit FP16 by DXGI),
///   self-redraws (typing, hover, style switching) match the 8-bit baseline and NEVER overwrite the
///   clean FP16 HDR pixels in the shared backing buffer!
/// - Must be created, invoked, and disposed on the same dedicated background thread.
/// </summary>
internal sealed unsafe class MagDesktopCapturer : IDisposable
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const uint LWA_ALPHA = 0x02;
    private const uint MW_FILTERMODE_EXCLUDE = 0;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int MaxExcludedWindows = 25;

    [StructLayout(LayoutKind.Sequential)]
    private struct MAGIMAGEHEADER
    {
        public uint width;
        public uint height;
        public Guid format;
        public uint stride;
        public uint offset;
        public UIntPtr cbSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    private delegate bool MagImageScalingCallback(
        IntPtr hwnd,
        IntPtr srcdata,
        MAGIMAGEHEADER srcheader,
        IntPtr destdata,
        MAGIMAGEHEADER destheader,
        Win32Interop.RECT unclipped,
        Win32Interop.RECT clipped,
        IntPtr dirty);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("Magnification.dll")]
    private static extern bool MagInitialize();

    [DllImport("Magnification.dll")]
    private static extern bool MagUninitialize();

    [DllImport("Magnification.dll")]
    private static extern bool MagSetWindowSource(IntPtr hwnd, Win32Interop.RECT rect);

    [DllImport("Magnification.dll")]
    private static extern bool MagSetWindowFilterList(IntPtr hwnd, uint dwFilterMode, int count, IntPtr[]? pHWND);

    [DllImport("Magnification.dll")]
    private static extern bool MagSetImageScalingCallback(IntPtr hwnd, MagImageScalingCallback? callback);

    private static readonly WndProcDelegate SharedWndProc = DefWindowProc;
    private static readonly object ClassRegisterLock = new();
    private static bool _classRegistered;
    private const string HostClassName = "GlassNoteMagBackdropHost_v1";

    private readonly MagImageScalingCallback _callbackDelegate;
    private IntPtr _hostHwnd;
    private IntPtr _magHwnd;
    private bool _magInitialized;
    private bool _disposed;
    private int _currentWidth;
    private int _currentHeight;
    private IntPtr[]? _lastExcludedHwnds;

    // Independent 8-bit Mag fingerprint baseline for the note region (protects DXGI FP16 HDR pixels!)
    private byte[] _baselinePixels = Array.Empty<byte>();
    private int _baselineX;
    private int _baselineY;
    private int _baselineW;
    private int _baselineH;
    private bool _hasBaseline;

    // Active synchronous capture target
    private byte[]? _targetBuffer;
    private object? _bufferWriteLock;
    private int _reqScreenX;
    private int _reqScreenY;
    private int _dstOffsetX;
    private int _dstOffsetY;
    private int _virtualWidth;
    private int _virtualHeight;
    private bool _forceWrite;
    private bool _baselineOnly;
    private bool _useBaselineDiff;
    private bool _callbackInvoked;
    private bool _callbackPixelsChanged;

    public bool IsAvailable => _magInitialized && _magHwnd != IntPtr.Zero && !_disposed;

    public MagDesktopCapturer()
    {
        _callbackDelegate = OnMagImageScaling;
    }

    public bool Initialize(int initialWidth, int initialHeight)
    {
        if (_disposed) return false;
        if (IsAvailable) return true;

        if (!MagInitialize())
            return false;
        _magInitialized = true;

        IntPtr hInst = GetModuleHandle(null);
        EnsureHostClassRegistered(hInst);

        int w = Math.Max(64, initialWidth);
        int h = Math.Max(64, initialHeight);

        _hostHwnd = CreateWindowEx(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            HostClassName,
            "GlassNoteMagHost",
            WS_POPUP,
            0, 0, w, h,
            IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

        if (_hostHwnd == IntPtr.Zero)
        {
            Cleanup();
            return false;
        }

        SetLayeredWindowAttributes(_hostHwnd, 0, 0, LWA_ALPHA);

        _magHwnd = CreateWindowEx(
            0,
            "Magnifier",
            "GlassNoteMagChild",
            WS_CHILD | WS_VISIBLE,
            0, 0, w, h,
            _hostHwnd, IntPtr.Zero, hInst, IntPtr.Zero);

        if (_magHwnd == IntPtr.Zero || !MagSetImageScalingCallback(_magHwnd, _callbackDelegate))
        {
            Cleanup();
            return false;
        }

        _currentWidth = w;
        _currentHeight = h;
        return true;
    }

    private static void EnsureHostClassRegistered(IntPtr hInst)
    {
        lock (ClassRegisterLock)
        {
            if (_classRegistered) return;
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(SharedWndProc),
                hInstance = hInst,
                lpszClassName = HostClassName
            };
            RegisterClassEx(ref wc);
            _classRegistered = true;
        }
    }

    public void InvalidateBaseline() => _hasBaseline = false;

    public bool UpdateExcludedWindows(IntPtr[] excludedHwnds)
    {
        if (!IsAvailable) return false;

        int count = Math.Min(excludedHwnds.Length, MaxExcludedWindows);
        if (_lastExcludedHwnds is not null && _lastExcludedHwnds.Length == count)
        {
            bool same = true;
            for (int i = 0; i < count; i++)
            {
                if (_lastExcludedHwnds[i] != excludedHwnds[i])
                {
                    same = false;
                    break;
                }
            }
            if (same) return true;
        }

        if (count == 0)
        {
            _lastExcludedHwnds = Array.Empty<IntPtr>();
            return MagSetWindowFilterList(_magHwnd, MW_FILTERMODE_EXCLUDE, 0, null);
        }

        var copy = new IntPtr[count];
        Array.Copy(excludedHwnds, copy, count);
        bool ok = MagSetWindowFilterList(_magHwnd, MW_FILTERMODE_EXCLUDE, count, copy);
        if (ok) _lastExcludedHwnds = copy;
        return ok;
    }

    /// <summary>
    /// Captures the region with excluded windows hidden by DWM.
    /// - When <paramref name="baselineOnly"/> is true: records ONLY the 8-bit Mag fingerprint baseline
    ///   without overwriting <paramref name="targetBuffer"/> (preserves DXGI 1.5 FP16 HDR pixels!).
    /// - When <paramref name="useBaselineDiff"/> is true: compares against the previous 8-bit Mag baseline
    ///   so unchanged underlying HDR content is NEVER overwritten by 8-bit Mag on self-redraws!
    /// </summary>
    public bool CaptureRegion(
        int screenX,
        int screenY,
        int width,
        int height,
        byte[] targetBuffer,
        int virtualLeft,
        int virtualTop,
        int virtualWidth,
        int virtualHeight,
        bool forceWrite,
        out bool pixelsChanged,
        bool baselineOnly = false,
        bool useBaselineDiff = false,
        object? bufferWriteLock = null)
    {
        pixelsChanged = false;
        if (!IsAvailable || targetBuffer.Length < virtualWidth * virtualHeight * 4)
            return false;

        int x0 = Math.Clamp(screenX, virtualLeft, virtualLeft + virtualWidth);
        int y0 = Math.Clamp(screenY, virtualTop, virtualTop + virtualHeight);
        int x1 = Math.Clamp(screenX + width, x0, virtualLeft + virtualWidth);
        int y1 = Math.Clamp(screenY + height, y0, virtualTop + virtualHeight);
        int cw = x1 - x0;
        int ch = y1 - y0;
        if (cw <= 0 || ch <= 0)
            return false;

        if (_currentWidth != cw || _currentHeight != ch)
        {
            SetWindowPos(_hostHwnd, IntPtr.Zero, 0, 0, cw, ch, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
            SetWindowPos(_magHwnd, IntPtr.Zero, 0, 0, cw, ch, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
            _currentWidth = cw;
            _currentHeight = ch;
        }

        _targetBuffer = targetBuffer;
        _bufferWriteLock = bufferWriteLock;
        _reqScreenX = x0;
        _reqScreenY = y0;
        _dstOffsetX = x0 - virtualLeft;
        _dstOffsetY = y0 - virtualTop;
        _virtualWidth = virtualWidth;
        _virtualHeight = virtualHeight;
        _forceWrite = forceWrite;
        _baselineOnly = baselineOnly;
        _useBaselineDiff = useBaselineDiff;
        _callbackInvoked = false;
        _callbackPixelsChanged = false;

        try
        {
            var srcRect = new Win32Interop.RECT { Left = x0, Top = y0, Right = x1, Bottom = y1 };
            bool ok = MagSetWindowSource(_magHwnd, srcRect);
            pixelsChanged = ok && _callbackInvoked && _callbackPixelsChanged;
            return ok && _callbackInvoked;
        }
        finally
        {
            _targetBuffer = null;
            _bufferWriteLock = null;
        }
    }

    private bool OnMagImageScaling(
        IntPtr hwnd,
        IntPtr srcdata,
        MAGIMAGEHEADER srcheader,
        IntPtr destdata,
        MAGIMAGEHEADER destheader,
        Win32Interop.RECT unclipped,
        Win32Interop.RECT clipped,
        IntPtr dirty)
    {
        _callbackInvoked = true;
        var dstBuf = _targetBuffer;
        if (dstBuf is null || srcdata == IntPtr.Zero)
            return true;

        int srcW = (int)srcheader.width;
        int srcH = (int)srcheader.height;
        int srcStride = (int)srcheader.stride;
        if (srcW <= 0 || srcH <= 0 || srcStride < srcW * 4)
            return true;

        int copyW = Math.Min(srcW, _virtualWidth - _dstOffsetX);
        int copyH = Math.Min(srcH, _virtualHeight - _dstOffsetY);
        if (copyW <= 0 || copyH <= 0 || _dstOffsetX < 0 || _dstOffsetY < 0)
            return true;

        int dstStride = _virtualWidth * 4;
        int rowBytes = copyW * 4;
        byte* srcBase = (byte*)srcdata + srcheader.offset;

        // Baseline-only mode: record 8-bit Mag fingerprint without touching the shared HDR backing buffer!
        if (_baselineOnly)
        {
            StoreBaseline(srcBase, srcStride, _reqScreenX, _reqScreenY, copyW, copyH);
            _callbackPixelsChanged = false;
            return true;
        }

        bool canCompareBaseline = _useBaselineDiff
            && _hasBaseline
            && _baselineX == _reqScreenX
            && _baselineY == _reqScreenY
            && _baselineW == copyW
            && _baselineH == copyH
            && _baselinePixels.Length >= copyW * copyH * 4;

        bool changed = _forceWrite;

        if (!changed && canCompareBaseline)
        {
            int stepY = Math.Max(1, Math.Min(6, copyH / 4));
            int stepX = Math.Max(1, Math.Min(6, copyW / 4));
            int baseStride = copyW * 4;
            fixed (byte* bPtr = _baselinePixels)
            {
                for (int row = 0; row < copyH && !changed; row += stepY)
                {
                    byte* sRow = srcBase + (long)row * srcStride;
                    byte* bRow = bPtr + (long)row * baseStride;
                    for (int col = 0; col < copyW; col += stepX)
                    {
                        int off = col * 4;
                        if (Math.Abs(sRow[off] - bRow[off]) > 1 ||
                            Math.Abs(sRow[off + 1] - bRow[off + 1]) > 1 ||
                            Math.Abs(sRow[off + 2] - bRow[off + 2]) > 1)
                        {
                            changed = true;
                            break;
                        }
                    }
                }
            }
        }
        else if (!changed)
        {
            int stepY = Math.Max(1, Math.Min(6, copyH / 4));
            int stepX = Math.Max(1, Math.Min(6, copyW / 4));
            fixed (byte* dstBase = dstBuf)
            {
                for (int row = 0; row < copyH && !changed; row += stepY)
                {
                    byte* sRow = srcBase + (long)row * srcStride;
                    byte* dRow = dstBase + (long)(_dstOffsetY + row) * dstStride + _dstOffsetX * 4;
                    for (int col = 0; col < copyW; col += stepX)
                    {
                        int off = col * 4;
                        if (Math.Abs(sRow[off] - dRow[off]) > 1 ||
                            Math.Abs(sRow[off + 1] - dRow[off + 1]) > 1 ||
                            Math.Abs(sRow[off + 2] - dRow[off + 2]) > 1)
                        {
                            changed = true;
                            break;
                        }
                    }
                }
            }
        }

        if (!changed)
        {
            _callbackPixelsChanged = false;
            return true;
        }

        // Real underlying change detected: copy ONLY the 16x16 tiles that actually changed vs baseline!
        // Acquire _bufferWriteLock ONLY around the sub-millisecond pixel blit (never across MagSetWindowSource!).
        if (canCompareBaseline)
        {
            const int tile = 16;
            int baseStride = copyW * 4;
            bool anyTileChanged = false;
            var writeLock = _bufferWriteLock;
            if (writeLock is not null) System.Threading.Monitor.Enter(writeLock);
            try
            {
                fixed (byte* dstBase = dstBuf)
                fixed (byte* bPtr = _baselinePixels)
                {
                    for (int ty = 0; ty < copyH; ty += tile)
                    {
                        int th = Math.Min(tile, copyH - ty);
                        for (int tx = 0; tx < copyW; tx += tile)
                        {
                            int tw = Math.Min(tile, copyW - tx);
                            bool tileDirty = _forceWrite;
                            if (!tileDirty)
                            {
                                for (int ry = 0; ry < th && !tileDirty; ry += 2)
                                {
                                    byte* sRow = srcBase + (long)(ty + ry) * srcStride + tx * 4;
                                    byte* bRow = bPtr + (long)(ty + ry) * baseStride + tx * 4;
                                    for (int rx = 0; rx < tw; rx += 2)
                                    {
                                        int off = rx * 4;
                                        if (Math.Abs(sRow[off] - bRow[off]) > 1 ||
                                            Math.Abs(sRow[off + 1] - bRow[off + 1]) > 1 ||
                                            Math.Abs(sRow[off + 2] - bRow[off + 2]) > 1)
                                        {
                                            tileDirty = true;
                                            break;
                                        }
                                    }
                                }
                            }

                            if (!tileDirty) continue;
                            anyTileChanged = true;
                            int tileRowBytes = tw * 4;
                            for (int ry = 0; ry < th; ry++)
                            {
                                byte* sRow = srcBase + (long)(ty + ry) * srcStride + tx * 4;
                                byte* dRow = dstBase + (long)(_dstOffsetY + ty + ry) * dstStride + (_dstOffsetX + tx) * 4;
                                byte* bRow = bPtr + (long)(ty + ry) * baseStride + tx * 4;
                                Win32Interop.CopyWithOpaqueAlpha(sRow, dRow, tileRowBytes);
                                Buffer.MemoryCopy(sRow, bRow, tileRowBytes, tileRowBytes);
                            }
                        }
                    }
                }
            }
            finally
            {
                if (writeLock is not null) System.Threading.Monitor.Exit(writeLock);
            }
            _callbackPixelsChanged = anyTileChanged;
            return true;
        }

        // Full region write when no matching baseline exists yet
        var fullLock = _bufferWriteLock;
        if (fullLock is not null) System.Threading.Monitor.Enter(fullLock);
        try
        {
            fixed (byte* dstBase = dstBuf)
            {
                for (int row = 0; row < copyH; row++)
                {
                    byte* sRow = srcBase + (long)row * srcStride;
                    byte* dRow = dstBase + (long)(_dstOffsetY + row) * dstStride + _dstOffsetX * 4;
                    Win32Interop.CopyWithOpaqueAlpha(sRow, dRow, rowBytes);
                }
            }
        }
        finally
        {
            if (fullLock is not null) System.Threading.Monitor.Exit(fullLock);
        }

        if (_useBaselineDiff)
            StoreBaseline(srcBase, srcStride, _reqScreenX, _reqScreenY, copyW, copyH);

        _callbackPixelsChanged = true;
        return true;
    }

    private void StoreBaseline(byte* srcBase, int srcStride, int sx, int sy, int w, int h)
    {
        int bytes = w * h * 4;
        if (_baselinePixels.Length < bytes)
            _baselinePixels = new byte[bytes];

        int dstStride = w * 4;
        fixed (byte* bBase = _baselinePixels)
        {
            for (int row = 0; row < h; row++)
            {
                Buffer.MemoryCopy(
                    srcBase + (long)row * srcStride,
                    bBase + (long)row * dstStride,
                    dstStride,
                    dstStride);
            }
        }

        _baselineX = sx;
        _baselineY = sy;
        _baselineW = w;
        _baselineH = h;
        _hasBaseline = true;
    }

    private void Cleanup()
    {
        if (_magHwnd != IntPtr.Zero)
        {
            try { MagSetImageScalingCallback(_magHwnd, null); } catch { }
            DestroyWindow(_magHwnd);
            _magHwnd = IntPtr.Zero;
        }
        if (_hostHwnd != IntPtr.Zero)
        {
            DestroyWindow(_hostHwnd);
            _hostHwnd = IntPtr.Zero;
        }
        if (_magInitialized)
        {
            try { MagUninitialize(); } catch { }
            _magInitialized = false;
        }
        _currentWidth = 0;
        _currentHeight = 0;
        _lastExcludedHwnds = null;
        _hasBaseline = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Cleanup();
    }
}
