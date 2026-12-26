using System;
using System.Runtime.InteropServices;
using Avalonia;
using SkiaSharp;

namespace GlassNote.Services;

/// <summary>
/// Zero-tear drag proxy window powered by pure-COM Microsoft DirectComposition
/// (<c>IDCompositionDevice</c> + <c>IDCompositionSurface</c> + <c>WS_EX_NOREDIRECTIONBITMAP</c>).
/// Unlike Win32 <c>UpdateLayeredWindow</c> (which overwrites a single-buffered GDI redirection
/// bitmap before async window-move messages reach DWM), DirectComposition commits BOTH the new
/// GPU surface pixels (<c>EndDraw</c>) AND the new visual offset (<c>SetOffsetX/Y</c>) inside ONE
/// true atomic compositor batch via <c>IDCompositionDevice::Commit()</c> — eliminating 100% of
/// 144Hz fast-drag frame-position tearing!
/// Falls back automatically to <c>UpdateLayeredWindow</c> only if D3D11/DComp initialization fails.
/// </summary>
internal sealed unsafe class AtomicDragProxy : IDisposable
{
    private const string WindowClassName = "GlassNote_AtomicDragProxy_v2";

    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid IID_IDCompositionDevice = new("c37ea93a-e7aa-450d-b16f-9746cb0407f3");

    private const int D3D_DRIVER_TYPE_HARDWARE = 1;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const uint DXGI_ALPHA_MODE_PREMULTIPLIED = 1;

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;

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
    private struct D3D11_BOX
    {
        public uint left;
        public uint top;
        public uint front;
        public uint right;
        public uint bottom;
        public uint back;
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

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        uint* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out uint pFeatureLevel,
        out IntPtr ppImmediateContext);

    [DllImport("dcomp.dll")]
    private static extern int DCompositionCreateDevice(
        IntPtr dxgiDevice,
        ref Guid iid,
        out IntPtr dcompositionDevice);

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
    private bool _isShown;
    private bool _disposed;

    // Primary path: pure-COM DirectComposition stationary virtual-screen overlay
    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _dcompDevice;
    private IntPtr _dcompTarget;
    private IntPtr _rootVisual;
    private IntPtr _cardVisual;
    private IntPtr _dcompSurface;
    private int _surfaceW;
    private int _surfaceH;
    private int _overlayLeft;
    private int _overlayTop;
    private bool _contentBound;
    private byte[] _stagingBuffer = Array.Empty<byte>();

    // Fallback path: UpdateLayeredWindow GDI DIBSection
    private IntPtr _memDc;
    private IntPtr _dib;
    private IntPtr _oldObj;
    private IntPtr _dibBits;
    private int _dibW;
    private int _dibH;

    private bool _useDirectComposition;

    internal IntPtr Handle => _hwnd;

    public AtomicDragProxy()
    {
        EnsureWindowClass();
        if (!TryInitDirectComposition())
        {
            ReleaseDCompObjects();
            InitLayeredFallback();
        }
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

    private bool TryInitDirectComposition()
    {
        IntPtr dxgiDev = IntPtr.Zero;
        try
        {
            var v = Win32Interop.GetVirtualScreenRect();
            _overlayLeft = v.Left;
            _overlayTop = v.Top;

            uint* levels = stackalloc uint[] { 0xb100, 0xb000, 0xa100, 0xa000 };
            int hr = D3D11CreateDevice(
                IntPtr.Zero,
                D3D_DRIVER_TYPE_HARDWARE,
                IntPtr.Zero,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                levels,
                4,
                D3D11_SDK_VERSION,
                out _d3dDevice,
                out _,
                out _d3dContext);
            if (hr < 0 || _d3dDevice == IntPtr.Zero || _d3dContext == IntPtr.Zero)
                return false;

            Guid dxgiIid = IID_IDXGIDevice;
            var qi = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(_d3dDevice, 0);
            hr = qi(_d3dDevice, ref dxgiIid, out dxgiDev);
            if (hr < 0 || dxgiDev == IntPtr.Zero)
                return false;

            Guid dcompIid = IID_IDCompositionDevice;
            hr = DCompositionCreateDevice(dxgiDev, ref dcompIid, out _dcompDevice);
            if (hr < 0 || _dcompDevice == IntPtr.Zero)
                return false;

            IntPtr hInst = GetModuleHandle(null);
            _hwnd = CreateWindowEx(
                WS_EX_NOREDIRECTIONBITMAP | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                WindowClassName,
                string.Empty,
                WS_POPUP,
                v.Left, v.Top, Math.Max(1, v.Width), Math.Max(1, v.Height),
                IntPtr.Zero,
                IntPtr.Zero,
                hInst,
                IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
                return false;

            // IDCompositionDevice::CreateTargetForHwnd (slot 6)
            var createTarget = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, out IntPtr, int>)GetVtbl(_dcompDevice, 6);
            hr = createTarget(_dcompDevice, _hwnd, 1, out _dcompTarget);
            if (hr < 0 || _dcompTarget == IntPtr.Zero)
                return false;

            // IDCompositionDevice::CreateVisual (slot 7)
            var createVisual = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtbl(_dcompDevice, 7);
            hr = createVisual(_dcompDevice, out _rootVisual);
            if (hr < 0 || _rootVisual == IntPtr.Zero)
                return false;

            // IDCompositionTarget::SetRoot (slot 3)
            var setRoot = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)GetVtbl(_dcompTarget, 3);
            hr = setRoot(_dcompTarget, _rootVisual);
            if (hr < 0)
                return false;

            hr = createVisual(_dcompDevice, out _cardVisual);
            if (hr < 0 || _cardVisual == IntPtr.Zero)
                return false;

            // IDCompositionVisual::AddVisual (slot 16)
            var addVisual = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr, int>)GetVtbl(_rootVisual, 16);
            hr = addVisual(_rootVisual, _cardVisual, 1, IntPtr.Zero);
            if (hr < 0)
                return false;

            // IDCompositionDevice::Commit (slot 3)
            var commit = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(_dcompDevice, 3);
            hr = commit(_dcompDevice);
            if (hr < 0)
                return false;

            _useDirectComposition = true;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            SafeRelease(ref dxgiDev);
        }
    }

    private void InitLayeredFallback()
    {
        _useDirectComposition = false;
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

    public void PrepareShow(bool topmost)
    {
        lock (_lock)
        {
            if (_disposed || _hwnd == IntPtr.Zero) return;

            if (_useDirectComposition)
            {
                var v = Win32Interop.GetVirtualScreenRect();
                _overlayLeft = v.Left;
                _overlayTop = v.Top;

                // Detach any content left from a previous drag so zero stale frame flashes on show
                SetVisualContent(_cardVisual, IntPtr.Zero);
                _contentBound = false;
                CommitDComp();

                SetWindowPos(
                    _hwnd,
                    topmost ? HWND_TOPMOST : HWND_TOP,
                    v.Left, v.Top, Math.Max(1, v.Width), Math.Max(1, v.Height),
                    SWP_NOACTIVATE);

                if (!_isShown)
                {
                    ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
                    _isShown = true;
                }
            }
            else
            {
                SetWindowPos(_hwnd, topmost ? HWND_TOPMOST : HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                if (!_isShown)
                {
                    ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
                    _isShown = true;
                }
            }
        }
    }

    /// <summary>
    /// Reads the finished premultiplied BGRA32 GPU frame from <paramref name="surface"/> and atomically
    /// updates BOTH the visual offset and pixel surface inside ONE DirectComposition <c>Commit()</c> batch
    /// (or <c>UpdateLayeredWindow</c> on fallback devices).
    /// Safe to invoke directly from the Avalonia compositor/render thread.
    /// </summary>
    public bool CommitAtomicFrame(SKSurface surface, PixelPoint screenPos)
    {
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

            if (_useDirectComposition)
                return CommitDirectCompositionFrame(snap, w, h, screenPos);

            return CommitLayeredFallbackFrame(snap, w, h, screenPos);
        }
    }

    private bool CommitDirectCompositionFrame(SKImage snap, int w, int h, PixelPoint screenPos)
    {
        int rowBytes = w * 4;
        int neededBytes = rowBytes * h;
        if (_stagingBuffer.Length < neededBytes)
            _stagingBuffer = new byte[neededBytes];

        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        fixed (byte* srcPtr = _stagingBuffer)
        {
            if (!snap.ReadPixels(info, (IntPtr)srcPtr, rowBytes, 0, 0))
                return false;

            if (!EnsureDCompSurface(w, h))
                return false;

            // IDCompositionSurface::BeginDraw (slot 3)
            Guid texIid = IID_ID3D11Texture2D;
            var beginDraw = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ref Guid, out IntPtr, out POINT, int>)GetVtbl(_dcompSurface, 3);
            int hr = beginDraw(_dcompSurface, IntPtr.Zero, ref texIid, out IntPtr tex, out POINT updateOffset);
            if (hr < 0 || tex == IntPtr.Zero)
            {
                SafeRelease(ref tex);
                return false;
            }

            try
            {
                var box = new D3D11_BOX
                {
                    left = (uint)updateOffset.X,
                    top = (uint)updateOffset.Y,
                    front = 0,
                    right = (uint)(updateOffset.X + w),
                    bottom = (uint)(updateOffset.Y + h),
                    back = 1
                };
                // ID3D11DeviceContext::UpdateSubresource (slot 48)
                var updateSub = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, D3D11_BOX*, IntPtr, uint, uint, void>)GetVtbl(_d3dContext, 48);
                updateSub(_d3dContext, tex, 0, &box, (IntPtr)srcPtr, (uint)rowBytes, 0);
            }
            finally
            {
                // MUST release the BeginDraw texture strictly BEFORE calling EndDraw()
                SafeRelease(ref tex);
            }

            // IDCompositionSurface::EndDraw (slot 4)
            var endDraw = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(_dcompSurface, 4);
            hr = endDraw(_dcompSurface);
            if (hr < 0)
                return false;

            if (!_contentBound)
            {
                hr = SetVisualContent(_cardVisual, _dcompSurface);
                if (hr < 0)
                    return false;
                _contentBound = true;
            }

            // CRITICAL: MSVC COM vtable order reverses overloads!
            //   Slot 3 = SetOffsetX(IDCompositionAnimation*)  -- DO NOT CALL
            //   Slot 4 = SetOffsetX(float)
            //   Slot 5 = SetOffsetY(IDCompositionAnimation*)  -- DO NOT CALL
            //   Slot 6 = SetOffsetY(float)
            var setOffsetX = (delegate* unmanaged[Stdcall]<IntPtr, float, int>)GetVtbl(_cardVisual, 4);
            var setOffsetY = (delegate* unmanaged[Stdcall]<IntPtr, float, int>)GetVtbl(_cardVisual, 6);
            setOffsetX(_cardVisual, (float)(screenPos.X - _overlayLeft));
            setOffsetY(_cardVisual, (float)(screenPos.Y - _overlayTop));

            return CommitDComp() >= 0;
        }
    }

    private bool CommitLayeredFallbackFrame(SKImage snap, int w, int h, PixelPoint screenPos)
    {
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

        return UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref ptDst, ref size, _memDc, ref ptSrc, 0, ref blend, ULW_ALPHA);
    }

    private bool EnsureDCompSurface(int w, int h)
    {
        if (_dcompSurface != IntPtr.Zero && _surfaceW == w && _surfaceH == h)
            return true;

        if (_cardVisual != IntPtr.Zero && _contentBound)
        {
            SetVisualContent(_cardVisual, IntPtr.Zero);
            _contentBound = false;
        }
        SafeRelease(ref _dcompSurface);
        _surfaceW = 0;
        _surfaceH = 0;

        // IDCompositionDevice::CreateSurface (slot 8)
        var createSurface = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, out IntPtr, int>)GetVtbl(_dcompDevice, 8);
        int hr = createSurface(_dcompDevice, (uint)w, (uint)h, DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_ALPHA_MODE_PREMULTIPLIED, out _dcompSurface);
        if (hr < 0 || _dcompSurface == IntPtr.Zero)
            return false;

        _surfaceW = w;
        _surfaceH = h;
        return true;
    }

    private int SetVisualContent(IntPtr visual, IntPtr content)
    {
        if (visual == IntPtr.Zero) return -1;
        // IDCompositionVisual::SetContent (slot 15)
        var setContent = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)GetVtbl(visual, 15);
        return setContent(visual, content);
    }

    private int CommitDComp()
    {
        if (_dcompDevice == IntPtr.Zero) return -1;
        // IDCompositionDevice::Commit (slot 3)
        var commit = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(_dcompDevice, 3);
        return commit(_dcompDevice);
    }

    public void Hide()
    {
        lock (_lock)
        {
            if (_disposed || _hwnd == IntPtr.Zero) return;
            if (_useDirectComposition && _cardVisual != IntPtr.Zero)
            {
                SetVisualContent(_cardVisual, IntPtr.Zero);
                _contentBound = false;
                CommitDComp();
            }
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

    private void ReleaseDCompObjects()
    {
        SafeRelease(ref _dcompSurface);
        SafeRelease(ref _cardVisual);
        SafeRelease(ref _rootVisual);
        SafeRelease(ref _dcompTarget);
        SafeRelease(ref _dcompDevice);
        SafeRelease(ref _d3dContext);
        SafeRelease(ref _d3dDevice);
        _surfaceW = 0;
        _surfaceH = 0;
        _contentBound = false;
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    private static IntPtr GetVtbl(IntPtr comPtr, int index)
    {
        IntPtr* vtbl = *(IntPtr**)comPtr;
        return vtbl[index];
    }

    private static void SafeRelease(ref IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
        {
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVtbl(ptr, 2);
            release(ptr);
            ptr = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _isShown = false;
            ReleaseDib();
            ReleaseDCompObjects();
            _stagingBuffer = Array.Empty<byte>();
        }
    }
}
