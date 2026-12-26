using System;
using System.Runtime.InteropServices;
using Avalonia;
using SkiaSharp;

namespace GlassNote.Services;

/// <summary>
/// Lightweight Win32 <c>WS_EX_LAYERED</c> drag proxy window driven exclusively by
/// <see cref="UpdateLayeredWindow"/> — the only Win32 API that commits window (X, Y) position
/// AND per-pixel premultiplied alpha bitmap inside ONE single atomic DWM kernel transaction.
/// Eliminates 100% of 144Hz DirectComposition vs SetWindowPos cross-frame phase-slip flicker!
/// </summary>
internal sealed class AtomicDragProxy : IDisposable
{
    private const string WindowClassName = "GlassNote_AtomicDragProxy_v1";

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;

    private const uint ULW_ALPHA = 0x00000002;
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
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

    // Pinned static delegate so GC never collects the window procedure
    private static readonly WndProcDelegate s_wndProc = DefWindowProc;
    private static readonly object s_classLock = new();
    private static bool s_classRegistered;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int X,
        int Y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hWnd,
        IntPtr hdcDst,
        ref POINT pptDst,
        ref SIZE psize,
        IntPtr hdcSrc,
        ref POINT pptSrc,
        uint crKey,
        ref BLENDFUNCTION pblend,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObj);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFO pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    private readonly object _lock = new();
    private IntPtr _hwnd;
    private IntPtr _memDc;
    private IntPtr _dib;
    private IntPtr _oldObj;
    private IntPtr _dibBits;
    private int _dibW;
    private int _dibH;
    private bool _isShown;
    private bool _disposed;

    public IntPtr Handle => _hwnd;
    public int LastWin32Error { get; private set; }

    public AtomicDragProxy()
    {
        EnsureWindowClass();
        IntPtr hInst = GetModuleHandle(null);
        _hwnd = CreateWindowEx(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            WindowClassName,
            string.Empty,
            WS_POPUP,
            0, 0, 1, 1,
            IntPtr.Zero,
            IntPtr.Zero,
            hInst,
            IntPtr.Zero);
    }

    private static void EnsureWindowClass()
    {
        lock (s_classLock)
        {
            if (s_classRegistered) return;
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = s_wndProc,
                hInstance = GetModuleHandle(null),
                lpszClassName = WindowClassName
            };
            RegisterClassEx(ref wc);
            s_classRegistered = true;
        }
    }

    public void PrepareShow(bool topmost)
    {
        lock (_lock)
        {
            if (_disposed || _hwnd == IntPtr.Zero) return;
            SetWindowPos(_hwnd, topmost ? HWND_TOPMOST : HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            if (!_isShown)
            {
                ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
                _isShown = true;
            }
        }
    }

    /// <summary>
    /// Reads the finished premultiplied BGRA32 GPU frame from <paramref name="surface"/> and atomically
    /// updates BOTH the proxy window position and bitmap pixels in one single Win32 DWM transaction.
    /// Safe to invoke directly from the Avalonia compositor/render thread.
    /// </summary>
    public bool CommitAtomicFrame(SKSurface surface, PixelPoint screenPos, out int frameWidth, out int frameHeight)
    {
        frameWidth = 0;
        frameHeight = 0;

        lock (_lock)
        {
            if (_disposed || _hwnd == IntPtr.Zero)
                return false;

            using var snap = surface.Snapshot();
            if (snap is null)
                return false;

            int w = snap.Width;
            int h = snap.Height;
            if (w <= 0 || h <= 0)
                return false;

            if (!EnsureDib(w, h))
                return false;

            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            if (!snap.ReadPixels(info, _dibBits, w * 4, 0, 0))
                return false;

            var ptDst = new POINT { X = screenPos.X, Y = screenPos.Y };
            var size = new SIZE { Width = w, Height = h };
            var ptSrc = new POINT { X = 0, Y = 0 };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AC_SRC_ALPHA
            };

            bool ok = UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref ptDst, ref size, _memDc, ref ptSrc, 0, ref blend, ULW_ALPHA);
            if (!ok)
            {
                LastWin32Error = Marshal.GetLastWin32Error();
                return false;
            }

            frameWidth = w;
            frameHeight = h;
            return true;
        }
    }

    public void Hide()
    {
        lock (_lock)
        {
            if (_disposed || _hwnd == IntPtr.Zero) return;
            if (_isShown)
            {
                ShowWindow(_hwnd, SW_HIDE);
                _isShown = false;
            }
        }
    }

    private bool EnsureDib(int w, int h)
    {
        if (_memDc != IntPtr.Zero && _dib != IntPtr.Zero && _dibBits != IntPtr.Zero && _dibW == w && _dibH == h)
            return true;

        ReleaseDib();

        IntPtr screenDc = GetDC(IntPtr.Zero);
        try
        {
            _memDc = CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero)
                return false;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down DIB matching Skia BGRA8888 row order
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB
                }
            };

            _dib = CreateDIBSection(_memDc, ref bmi, DIB_RGB_COLORS, out _dibBits, IntPtr.Zero, 0);
            if (_dib == IntPtr.Zero || _dibBits == IntPtr.Zero)
            {
                ReleaseDib();
                return false;
            }

            _oldObj = SelectObject(_memDc, _dib);
            _dibW = w;
            _dibH = h;
            return true;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void ReleaseDib()
    {
        if (_memDc != IntPtr.Zero && _oldObj != IntPtr.Zero)
        {
            SelectObject(_memDc, _oldObj);
            _oldObj = IntPtr.Zero;
        }
        if (_dib != IntPtr.Zero)
        {
            DeleteObject(_dib);
            _dib = IntPtr.Zero;
        }
        if (_memDc != IntPtr.Zero)
        {
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
        _dibW = 0;
        _dibH = 0;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _isShown = false;
            ReleaseDib();
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
        }
    }
}
