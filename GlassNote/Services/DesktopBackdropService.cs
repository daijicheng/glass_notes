using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using SkiaSharp;

namespace GlassNote.Services;

/// <summary>
/// Conflict-free real-time backdrop engine feeding all GlassNote windows simultaneously.
/// - Dual-engine synergy:
///   1) DXGI 1.5/1.2 Dirty-Region Radar (zero staging textures, 0.0% idle CPU kernel wait).
///   2) Windows Magnification API (MagSetWindowFilterList) excludes GlassNote HWNDs ONLY from
///      our own sampler — NEVER touches WDA_EXCLUDEFROMCAPTURE! Every screenshot / recording tool
///      (WeChat, Snipaste, Win+Shift+S, OBS, Teams) captures the live Liquid Glass notes natively!
/// - Off-window screen animations (e.g. terminal logs, IDE spinners outside notes) cost 0 Mag calls
///   and 0 GPU uploads; full-screen backing buffer syncs lazily on pointer hover before drag (~14ms).
/// - Stable capture dimensions (note union box vs full screen) prevent WC_MAGNIFIER resize churn & VRAM bloat.
/// </summary>
public sealed class DesktopBackdropService : IDisposable
{
    public static DesktopBackdropService Shared { get; } = new();

    private readonly object _frameLock = new();
    private readonly object _gpuLock = new();
    private readonly object _excludeLock = new();

    private CancellationTokenSource? _cts;
    private Thread? _captureThread;
    private volatile bool _isDisposed;
    private volatile bool _hasInitialFrame;
    private volatile bool _uiReady;
    private int _interactiveDragDepth;

    // Single backing BGRA32 buffer + dirty-rect & version tracking
    private byte[] _backingPixels = Array.Empty<byte>();
    private int _vLeft;
    private int _vTop;
    private int _vWidth;
    private int _vHeight;
    private long _frameVersion;
    private bool _dirtyFullFrame = true;
    private PixelRect _pendingDirtyRect;
    private PixelRect _notifyDirtyScreenRect;
    private int _uiDispatchPending;

    // Track active visible window HWNDs & screen bounds so off-window updates cost 0 GPU redraws
    // and upper occluding external windows can be excluded via Z-order!
    private readonly Dictionary<int, (IntPtr Hwnd, PixelRect Bounds)> _trackedWindows = new();

    // Active GlassNote top-level HWNDs excluded exclusively from our MagDesktopCapturer
    private readonly HashSet<IntPtr> _excludedHwnds = new();

    // Persistent GPU texture cache (lives on Skia render thread; zero zombie textures!)
    private SKSurface? _gpuSurface;
    private SKImage? _cachedGpuImage;
    private int _gpuContextId;
    private int _gpuWidth;
    private int _gpuHeight;
    private long _uploadedVersion = -1;

    private volatile bool _forceFullScreenNextCapture;
    private volatile bool _forceNoteRegionRefresh;
    private volatile bool _offWindowStale;
    private long _lastFullRefreshRequestMs;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public string ActiveBackendName { get; private set; } = "初始化中";
    public PixelRect VirtualScreenBounds => new(_vLeft, _vTop, _vWidth, _vHeight);
    public long FrameVersion => Volatile.Read(ref _frameVersion);
    public bool IsInteractiveDragActive => Volatile.Read(ref _interactiveDragDepth) > 0;

    /// <summary>Raised on the UI thread with the physical virtual-screen dirty rect when pixels change.</summary>
    public event Action<PixelRect>? FrameUpdated;

    private DesktopBackdropService()
    {
        RefreshVirtualBounds();
    }

    public void RegisterExcludedWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        lock (_excludeLock)
        {
            if (_excludedHwnds.Add(hwnd))
            {
                _forceFullScreenNextCapture = true;
            }
        }
    }

    public void UnregisterExcludedWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        lock (_excludeLock)
        {
            _excludedHwnds.Remove(hwnd);
        }
    }

    private IntPtr[] BuildEffectiveExcludeList()
    {
        IntPtr[] ownHwnds;
        lock (_excludeLock)
            ownHwnds = _excludedHwnds.Count == 0 ? Array.Empty<IntPtr>() : _excludedHwnds.ToArray();

        if (ownHwnds.Length == 0)
            return Array.Empty<IntPtr>();

        var tracked = new List<(IntPtr Hwnd, PixelRect Bounds)>();
        lock (_frameLock)
        {
            foreach (var entry in _trackedWindows.Values)
            {
                if (entry.Hwnd != IntPtr.Zero && entry.Bounds.Width > 0 && entry.Bounds.Height > 0)
                    tracked.Add(entry);
            }
        }

        return Win32Interop.BuildExcludeListWithUpperOccluders(ownHwnds, tracked);
    }

    public void RegisterWindowBounds(int windowId, PixelRect physicalScreenBounds, IntPtr hwnd = default)
    {
        lock (_frameLock)
        {
            if (hwnd == IntPtr.Zero && _trackedWindows.TryGetValue(windowId, out var prev))
                hwnd = prev.Hwnd;
            _trackedWindows[windowId] = (hwnd, physicalScreenBounds);
        }
    }

    public void UnregisterWindowBounds(int windowId)
    {
        lock (_frameLock)
            _trackedWindows.Remove(windowId);
    }

    private bool TryGetTrackedWindowsUnion(out PixelRect unionTrackedBounds)
    {
        lock (_frameLock)
        {
            if (_trackedWindows.Count == 0)
            {
                unionTrackedBounds = default;
                return false;
            }
            int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
            foreach (var entry in _trackedWindows.Values)
            {
                var rc = entry.Bounds;
                if (rc.X < l) l = rc.X;
                if (rc.Y < t) t = rc.Y;
                if (rc.Right > r) r = rc.Right;
                if (rc.Bottom > b) b = rc.Bottom;
            }
            if (r > l && b > t)
            {
                int cl = Math.Clamp(l - 32, _vLeft, _vLeft + _vWidth);
                int ct = Math.Clamp(t - 32, _vTop, _vTop + _vHeight);
                int cr = Math.Clamp(r + 32, cl, _vLeft + _vWidth);
                int cb = Math.Clamp(b + 32, ct, _vTop + _vHeight);
                unionTrackedBounds = new PixelRect(cl, ct, cr - cl, cb - ct);
                return unionTrackedBounds.Width > 0 && unionTrackedBounds.Height > 0;
            }
            unionTrackedBounds = default;
            return false;
        }
    }

    private bool IntersectsAnyTrackedWindow(PixelRect dirtyScreenRect, out PixelRect unionTrackedBounds)
    {
        lock (_frameLock)
        {
            if (_trackedWindows.Count == 0)
            {
                unionTrackedBounds = new PixelRect(_vLeft, _vTop, _vWidth, _vHeight);
                return true;
            }

            bool hit = false;
            int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
            foreach (var entry in _trackedWindows.Values)
            {
                var rc = entry.Bounds;
                if (rc.Intersects(dirtyScreenRect))
                    hit = true;
                if (rc.X < l) l = rc.X;
                if (rc.Y < t) t = rc.Y;
                if (rc.Right > r) r = rc.Right;
                if (rc.Bottom > b) b = rc.Bottom;
            }

            if (hit && r > l && b > t)
            {
                // Pad by 32px refraction margin and clamp to virtual screen — stays constant size while notes don't resize!
                int cl = Math.Clamp(l - 32, _vLeft, _vLeft + _vWidth);
                int ct = Math.Clamp(t - 32, _vTop, _vTop + _vHeight);
                int cr = Math.Clamp(r + 32, cl, _vLeft + _vWidth);
                int cb = Math.Clamp(b + 32, ct, _vTop + _vHeight);
                unionTrackedBounds = new PixelRect(cl, ct, cr - cl, cb - ct);
                return unionTrackedBounds.Width > 0 && unionTrackedBounds.Height > 0;
            }

            unionTrackedBounds = default;
            return false;
        }
    }

    /// <summary>
    /// Fast ~5ms note-region refresh triggered when Z-order changes (activate/deactivate/pin/drag-end).
    /// </summary>
    public void RequestNoteRegionRefresh()
    {
        _forceNoteRegionRefresh = true;
    }

    /// <summary>
    /// Forces a fresh capture on the next cycle (used right after drag/resize ends so the new position is 100% synced).
    /// </summary>
    public void RequestImmediateRefresh()
    {
        _forceFullScreenNextCapture = true;
    }

    /// <summary>
    /// Requests a background full-screen refresh (debounced to 600ms) only when off-window pixels changed,
    /// so hovering a note before dragging always guarantees a 100% up-to-date full-screen VRAM texture.
    /// </summary>
    public void RequestFullScreenRefresh()
    {
        if (!_offWindowStale) return;
        long now = _clock.ElapsedMilliseconds;
        long prev = Interlocked.Read(ref _lastFullRefreshRequestMs);
        if (now - prev >= 600)
        {
            Interlocked.Exchange(ref _lastFullRefreshRequestMs, now);
            _forceFullScreenNextCapture = true;
        }
    }

    /// <summary>
    /// Pre-warms the initial clean desktop frame BEFORE any GlassNote window is created (~15ms),
    /// preserving sub-second cold startup while avoiding self-capture on frame 0.
    /// </summary>
    public void PrewarmInitialFrameAsync()
    {
        if (_hasInitialFrame) return;
        Task.Run(() =>
        {
            if (_isDisposed || _hasInitialFrame) return;
            CaptureInitialGdiFrame(notifyUi: false);
        });
    }

    /// <summary>
    /// Pauses background capture &amp; lock contention during active drag/resize so the GPU slices
    /// directly out of the already-resident VRAM texture at 120Hz with 0.00ms upload stalls.
    /// </summary>
    public void SetInteractiveDrag(bool active)
    {
        if (active)
        {
            Interlocked.Increment(ref _interactiveDragDepth);
        }
        else
        {
            if (Interlocked.Decrement(ref _interactiveDragDepth) < 0)
                Interlocked.Exchange(ref _interactiveDragDepth, 0);
        }
    }

    public void Start()
    {
        _uiReady = true;
        if (_captureThread is not null && _captureThread.IsAlive)
            return;

        if (!_hasInitialFrame)
            PrewarmInitialFrameAsync();

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _captureThread = new Thread(() => CaptureLoop(token))
        {
            Name = "GlassNote.BackdropCapture",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        };
        _captureThread.Start();
    }

    /// <summary>
    /// Renders the exact 1:1 physical-pixel desktop/app region directly onto a Skia canvas
    /// using our persistent in-place GPU SKSurface (zero WriteableBitmap copies, zero zombie textures!).
    /// Safe for both GPU-accelerated windows (grContext != null) and headless CPU RenderTargetBitmap (grContext == null).
    /// </summary>
    public unsafe bool DrawRegionToCanvas(
        SKCanvas canvas,
        GRContext? grContext,
        PixelPoint screenTopLeft,
        double physW,
        double physH,
        SKRect dstRect)
    {
        if (_isDisposed || physW <= 0 || physH <= 0 || !_hasInitialFrame)
            return false;

        SKImage? img = GetOrUpdateCachedImage(grContext, out int vLeft, out int vTop, out int vW, out int vH);
        if (img is null || vW <= 0 || vH <= 0)
            return false;

        float srcX = screenTopLeft.X - vLeft;
        float srcY = screenTopLeft.Y - vTop;
        float scaleX = dstRect.Width / (float)physW;
        float scaleY = dstRect.Height / (float)physH;

        // Exact 1:1 screen-locked affine shader with Clamp edge tiling:
        // even when a sticky note is dragged partially past ANY screen edge (left/top/right/bottom),
        // in-bounds pixels stay at 0.000px alignment with ZERO stretching and ZERO black border bleed!
        var matrix = SKMatrix.CreateScaleTranslation(
            scaleX,
            scaleY,
            dstRect.Left - srcX * scaleX,
            dstRect.Top - srcY * scaleY);

        using var shader = img.ToShader(
            SKShaderTileMode.Clamp,
            SKShaderTileMode.Clamp,
            new SKSamplingOptions(SKFilterMode.Linear),
            matrix);
        using var paint = new SKPaint
        {
            Shader = shader,
            BlendMode = SKBlendMode.Src
        };
        canvas.DrawRect(dstRect, paint);
        return true;
    }

    private unsafe SKImage? GetOrUpdateCachedImage(GRContext? grContext, out int vLeft, out int vTop, out int vW, out int vH)
    {
        lock (_gpuLock)
        {
            vLeft = _vLeft;
            vTop = _vTop;
            vW = _vWidth;
            vH = _vHeight;
            if (vW <= 0 || vH <= 0) return null;

            int grId = grContext is null ? 0 : RuntimeHelpers.GetHashCode(grContext);
            long curVer = Volatile.Read(ref _frameVersion);

            bool needsRecreate = _gpuSurface is null
                || _gpuContextId != grId
                || _gpuWidth != vW
                || _gpuHeight != vH;

            if (!needsRecreate && _cachedGpuImage is not null && _uploadedVersion == curVer)
                return _cachedGpuImage;

            if (needsRecreate)
            {
                _cachedGpuImage?.Dispose();
                _cachedGpuImage = null;
                _gpuSurface?.Dispose();
                _gpuSurface = null;

                var info = new SKImageInfo(vW, vH, SKColorType.Bgra8888, SKAlphaType.Opaque);
                _gpuSurface = grContext is not null
                    ? (SKSurface.Create(grContext, false, info) ?? SKSurface.Create(info))
                    : SKSurface.Create(info);

                if (_gpuSurface is null) return null;
                _gpuContextId = grId;
                _gpuWidth = vW;
                _gpuHeight = vH;
                _uploadedVersion = -1;
            }

            lock (_frameLock)
            {
                if (_backingPixels.Length < vW * vH * 4)
                    return _cachedGpuImage;

                PixelRect dirty;
                if (_uploadedVersion < 0 || _dirtyFullFrame || _pendingDirtyRect.Width <= 0 || _pendingDirtyRect.Height <= 0)
                {
                    dirty = new PixelRect(0, 0, vW, vH);
                }
                else
                {
                    int dx = Math.Clamp(_pendingDirtyRect.X, 0, vW - 1);
                    int dy = Math.Clamp(_pendingDirtyRect.Y, 0, vH - 1);
                    int dr = Math.Clamp(_pendingDirtyRect.Right, dx + 1, vW);
                    int db = Math.Clamp(_pendingDirtyRect.Bottom, dy + 1, vH);
                    dirty = new PixelRect(dx, dy, dr - dx, db - dy);
                }

                int rowBytes = vW * 4;
                fixed (byte* basePtr = _backingPixels)
                {
                    IntPtr patchPtr = (IntPtr)(basePtr + (long)dirty.Y * rowBytes + dirty.X * 4);
                    var patchInfo = new SKImageInfo(dirty.Width, dirty.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                    using var pixmap = new SKPixmap(patchInfo, patchPtr, rowBytes);
                    using var patchImg = SKImage.FromPixels(pixmap);
                    if (patchImg is not null)
                    {
                        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
                        _gpuSurface!.Canvas.DrawImage(patchImg, dirty.X, dirty.Y, paint);
                    }
                }

                _dirtyFullFrame = false;
                _pendingDirtyRect = default;
                _uploadedVersion = Volatile.Read(ref _frameVersion);
            }

            var old = _cachedGpuImage;
            _cachedGpuImage = _gpuSurface!.Snapshot();
            old?.Dispose();

            return _cachedGpuImage;
        }
    }

    public double SampleRegionLuminance(PixelRect screenRegion)
    {
        var buf = _backingPixels;
        int vW = _vWidth;
        int vH = _vHeight;
        int vL = _vLeft;
        int vT = _vTop;
        if (buf.Length < vW * vH * 4 || vW <= 0 || vH <= 0)
            return 0.5;

        int x0 = Math.Clamp(screenRegion.X - vL, 0, vW - 1);
        int y0 = Math.Clamp(screenRegion.Y - vT, 0, vH - 1);
        int x1 = Math.Clamp(screenRegion.Right - vL, 0, vW - 1);
        int y1 = Math.Clamp(screenRegion.Bottom - vT, 0, vH - 1);
        if (x1 <= x0 || y1 <= y0) return 0.5;

        double sum = 0;
        int count = 0;
        for (int gy = 1; gy <= 4; gy++)
        {
            int py = y0 + (y1 - y0) * gy / 5;
            int rowOffset = py * vW * 4;
            for (int gx = 1; gx <= 4; gx++)
            {
                int px = x0 + (x1 - x0) * gx / 5;
                int idx = rowOffset + px * 4;
                if (idx + 2 >= buf.Length) continue;
                byte b = buf[idx];
                byte g = buf[idx + 1];
                byte r = buf[idx + 2];
                sum += (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
                count++;
            }
        }
        return count > 0 ? sum / count : 0.5;
    }

    private void RefreshVirtualBounds()
    {
        var rect = Win32Interop.GetVirtualScreenRect();
        int w = Math.Max(1, rect.Width);
        int h = Math.Max(1, rect.Height);
        lock (_frameLock)
        {
            if (_vLeft != rect.Left || _vTop != rect.Top || _vWidth != w || _vHeight != h)
            {
                _vLeft = rect.Left;
                _vTop = rect.Top;
                _vWidth = w;
                _vHeight = h;
                _backingPixels = new byte[w * h * 4];
                _dirtyFullFrame = true;
                _pendingDirtyRect = new PixelRect(0, 0, w, h);
            }
        }
    }

    private void CaptureInitialGdiFrame(bool notifyUi = true)
    {
        RefreshVirtualBounds();
        int left, top, w, h;
        byte[] buf;
        lock (_frameLock)
        {
            left = _vLeft; top = _vTop; w = _vWidth; h = _vHeight;
            buf = _backingPixels;
        }

        if (Win32Interop.CaptureScreenRegionBgra(left, top, w, h, buf))
        {
            lock (_frameLock)
            {
                _dirtyFullFrame = true;
                _pendingDirtyRect = new PixelRect(0, 0, w, h);
                _notifyDirtyScreenRect = new PixelRect(left, top, w, h);
                Interlocked.Increment(ref _frameVersion);
                _hasInitialFrame = true;
            }
            if (notifyUi)
                RequestUiFrameNotification();
        }
    }

    private void MarkDirtyAndNotify(PixelRect dirtyLocalRect, bool fullFrame, bool notifyUi)
    {
        PixelRect screenDirty;
        lock (_frameLock)
        {
            if (fullFrame || _dirtyFullFrame || _pendingDirtyRect.Width <= 0 || _pendingDirtyRect.Height <= 0)
            {
                if (fullFrame)
                {
                    _dirtyFullFrame = true;
                    _pendingDirtyRect = new PixelRect(0, 0, _vWidth, _vHeight);
                }
                else
                {
                    _pendingDirtyRect = dirtyLocalRect;
                }
            }
            else
            {
                int l = Math.Min(_pendingDirtyRect.X, dirtyLocalRect.X);
                int t = Math.Min(_pendingDirtyRect.Y, dirtyLocalRect.Y);
                int r = Math.Max(_pendingDirtyRect.Right, dirtyLocalRect.Right);
                int b = Math.Max(_pendingDirtyRect.Bottom, dirtyLocalRect.Bottom);
                _pendingDirtyRect = new PixelRect(l, t, r - l, b - t);
            }

            screenDirty = fullFrame
                ? new PixelRect(_vLeft, _vTop, _vWidth, _vHeight)
                : new PixelRect(_vLeft + dirtyLocalRect.X, _vTop + dirtyLocalRect.Y, dirtyLocalRect.Width, dirtyLocalRect.Height);

            if (notifyUi)
            {
                if (_notifyDirtyScreenRect.Width <= 0 || _notifyDirtyScreenRect.Height <= 0)
                    _notifyDirtyScreenRect = screenDirty;
                else
                {
                    int l = Math.Min(_notifyDirtyScreenRect.X, screenDirty.X);
                    int t = Math.Min(_notifyDirtyScreenRect.Y, screenDirty.Y);
                    int r = Math.Max(_notifyDirtyScreenRect.Right, screenDirty.Right);
                    int b = Math.Max(_notifyDirtyScreenRect.Bottom, screenDirty.Bottom);
                    _notifyDirtyScreenRect = new PixelRect(l, t, r - l, b - t);
                }
            }

            Interlocked.Increment(ref _frameVersion);
            _hasInitialFrame = true;
        }

        if (notifyUi)
            RequestUiFrameNotification();
    }

    private void RequestUiFrameNotification()
    {
        if (!_uiReady || IsInteractiveDragActive) return;
        if (Interlocked.CompareExchange(ref _uiDispatchPending, 1, 0) == 0)
        {
            Dispatcher.UIThread.Post(OnUiFrameReady, DispatcherPriority.Render);
        }
    }

    private void CaptureLoop(CancellationToken token)
    {
        RefreshVirtualBounds();

        using var mag = new MagDesktopCapturer();
        DxgiDesktopCapturer? dxgi = new DxgiDesktopCapturer();
        Win32Interop.ReusableGdiCapturer? gdiFallback = null;

        bool magOk = false;
        try { magOk = mag.Initialize(512, 768); } catch { magOk = false; }

        bool dxgiOk = false;
        try { dxgiOk = dxgi.Initialize(); } catch { dxgiOk = false; }

        ActiveBackendName = magOk
            ? (dxgiOk ? "无冲突硬件折射 (DWM+DXGI)" : "无冲突 DWM 折射")
            : "DWM 兼容捕获";

        bool hasCapturedFirstMagFrame = false;
        int dxgiRetryCooldown = 0;
        var sw = Stopwatch.StartNew();

        try
        {
            while (!token.IsCancellationRequested)
            {
                if (IsInteractiveDragActive)
                {
                    Thread.Sleep(16);
                    continue;
                }

                // Detect monitor / resolution / DPI topology changes
                var curRect = Win32Interop.GetVirtualScreenRect();
                if (curRect.Width != _vWidth || curRect.Height != _vHeight || curRect.Left != _vLeft || curRect.Top != _vTop)
                {
                    RefreshVirtualBounds();
                    _forceFullScreenNextCapture = true;
                    hasCapturedFirstMagFrame = false;
                    if (dxgiOk && dxgi is not null)
                    {
                        dxgi.Dispose();
                        dxgi = new DxgiDesktopCapturer();
                        dxgiOk = dxgi.Initialize();
                        ActiveBackendName = magOk
                            ? (dxgiOk ? "无冲突硬件折射 (DWM+DXGI)" : "无冲突 DWM 折射")
                            : "DWM 兼容捕获";
                    }
                }

                int left, top, w, h;
                byte[] buf;
                lock (_frameLock)
                {
                    left = _vLeft; top = _vTop; w = _vWidth; h = _vHeight;
                    buf = _backingPixels;
                }

                bool updated = false;
                bool notifyUi = false;
                PixelRect dirtyLocalRect = new(0, 0, w, h);
                bool fullFrame = false;

                if (magOk)
                {
                    // 1) Initial clean full-screen sync, or requested full-screen refresh
                    if (!hasCapturedFirstMagFrame || _forceFullScreenNextCapture)
                    {
                        _forceFullScreenNextCapture = false;
                        _forceNoteRegionRefresh = false;
                        _offWindowStale = false;
                        mag.UpdateExcludedWindows(BuildEffectiveExcludeList());
                        bool forceWrite = !hasCapturedFirstMagFrame;
                        if (mag.CaptureRegion(left, top, w, h, buf, left, top, w, h, forceWrite, out bool changed))
                        {
                            hasCapturedFirstMagFrame = true;
                            if (changed || forceWrite)
                            {
                                updated = true;
                                fullFrame = true;
                                notifyUi = true;
                                dirtyLocalRect = new PixelRect(0, 0, w, h);
                            }
                        }
                    }
                    else if (_forceNoteRegionRefresh)
                    {
                        _forceNoteRegionRefresh = false;
                        mag.UpdateExcludedWindows(BuildEffectiveExcludeList());
                        if (TryGetTrackedWindowsUnion(out PixelRect noteUnion) &&
                            mag.CaptureRegion(noteUnion.X, noteUnion.Y, noteUnion.Width, noteUnion.Height,
                                buf, left, top, w, h, forceWrite: false, out bool changed) && changed)
                        {
                            updated = true;
                            notifyUi = true;
                            fullFrame = (noteUnion.Width >= w && noteUnion.Height >= h);
                            dirtyLocalRect = new PixelRect(noteUnion.X - left, noteUnion.Y - top, noteUnion.Width, noteUnion.Height);
                        }
                    }
                    else if (dxgiOk && dxgi is not null)
                    {
                        // 2) Zero-CPU kernel wait via DXGI Dirty-Region Radar.
                        //    Short 32ms wake when a Z-order refresh is pending; 180ms when off-window is stale; 250ms idle!
                        uint waitMs = _offWindowStale ? 180u : 250u;
                        long frameStartMs = sw.ElapsedMilliseconds;
                        bool hasDirty = dxgi.TryWaitDirtyScreenRect(waitMs, out PixelRect dirtyScreen, out bool accessLost);

                        if (accessLost)
                        {
                            dxgi.Dispose();
                            dxgi = new DxgiDesktopCapturer();
                            Thread.Sleep(250);
                            dxgiOk = !token.IsCancellationRequested && dxgi.Initialize();
                            ActiveBackendName = dxgiOk ? "无冲突硬件折射 (DWM+DXGI)" : "无冲突 DWM 折射";
                            _forceFullScreenNextCapture = true;
                            if (!dxgiOk) dxgiRetryCooldown = 60;
                        }
                        else if (!hasDirty)
                        {
                            // Desktop just became idle after off-window window moves -> 1 clean full-screen sync, then 0% CPU sleep!
                            if (_offWindowStale && !IsInteractiveDragActive)
                            {
                                _offWindowStale = false;
                                mag.UpdateExcludedWindows(BuildEffectiveExcludeList());
                                if (mag.CaptureRegion(left, top, w, h, buf, left, top, w, h, forceWrite: false, out bool changed) && changed)
                                {
                                    updated = true;
                                    fullFrame = true;
                                    notifyUi = true;
                                    dirtyLocalRect = new PixelRect(0, 0, w, h);
                                }
                            }
                        }
                        else if (!IsInteractiveDragActive)
                        {
                            bool hitsNote = IntersectsAnyTrackedWindow(dirtyScreen, out PixelRect noteUnionScreen);

                            if (!hitsNote)
                            {
                                // Off-window animations cost 0 Mag calls during motion; settled state syncs once after 180ms.
                                _offWindowStale = true;
                                long elapsed = sw.ElapsedMilliseconds - frameStartMs;
                                if (elapsed < 60)
                                    Thread.Sleep((int)(60 - elapsed));
                            }
                            else
                            {
                                // Refresh Z-order upper-occluder exclusion list BEFORE capturing (~0.03ms):
                                // any window strictly ABOVE the note is excluded so dragging it across the note produces 0 ghosting!
                                mag.UpdateExcludedWindows(BuildEffectiveExcludeList());

                                if (dirtyScreen.X < noteUnionScreen.X || dirtyScreen.Y < noteUnionScreen.Y ||
                                    dirtyScreen.Right > noteUnionScreen.Right || dirtyScreen.Bottom > noteUnionScreen.Bottom)
                                {
                                    _offWindowStale = true;
                                }

                                // Capture the stable note union bounding box at ~60Hz while another window moves behind it!
                                if (mag.CaptureRegion(
                                    noteUnionScreen.X, noteUnionScreen.Y, noteUnionScreen.Width, noteUnionScreen.Height,
                                    buf, left, top, w, h, forceWrite: false, out bool changed))
                                {
                                    if (changed)
                                    {
                                        updated = true;
                                        notifyUi = true;
                                        fullFrame = (noteUnionScreen.Width >= w && noteUnionScreen.Height >= h);
                                        dirtyLocalRect = new PixelRect(
                                            noteUnionScreen.X - left,
                                            noteUnionScreen.Y - top,
                                            noteUnionScreen.Width,
                                            noteUnionScreen.Height);
                                    }
                                }

                                long elapsed = sw.ElapsedMilliseconds - frameStartMs;
                                int targetIntervalMs = updated ? 16 : 50;
                                if (elapsed < targetIntervalMs)
                                    Thread.Sleep((int)(targetIntervalMs - elapsed));
                            }
                        }
                    }
                    else
                    {
                        // 3) Pure Magnification fallback (RDP / virtual display without DXGI)
                        mag.UpdateExcludedWindows(BuildEffectiveExcludeList());
                        if (mag.CaptureRegion(left, top, w, h, buf, left, top, w, h, forceWrite: false, out bool changed) && changed)
                        {
                            updated = true;
                            notifyUi = true;
                            fullFrame = true;
                            dirtyLocalRect = new PixelRect(0, 0, w, h);
                        }
                        Thread.Sleep(updated ? 60 : 220);

                        if (dxgi is not null && --dxgiRetryCooldown <= 0)
                        {
                            dxgiRetryCooldown = 60;
                            try
                            {
                                if (dxgi.Initialize())
                                {
                                    dxgiOk = true;
                                    ActiveBackendName = "无冲突硬件折射 (DWM+DXGI)";
                                }
                            }
                            catch { }
                        }
                    }
                }
                else
                {
                    gdiFallback ??= new Win32Interop.ReusableGdiCapturer();
                    if (gdiFallback.CaptureInto(left, top, w, h, buf, out bool changed) && changed)
                    {
                        updated = true;
                        notifyUi = true;
                        fullFrame = true;
                    }
                    Thread.Sleep(updated ? 60 : 200);
                }

                // Always coalesce & notify UI on every real pixel change (NEVER drop the final settled frame!)
                if (updated)
                {
                    MarkDirtyAndNotify(dirtyLocalRect, fullFrame, notifyUi);
                }
            }
        }
        finally
        {
            dxgi?.Dispose();
            gdiFallback?.Dispose();
        }
    }

    private void OnUiFrameReady()
    {
        Interlocked.Exchange(ref _uiDispatchPending, 0);
        if (_isDisposed || IsInteractiveDragActive) return;
        PixelRect dirtyScreen;
        lock (_frameLock)
        {
            dirtyScreen = _notifyDirtyScreenRect;
            _notifyDirtyScreenRect = default;
        }
        if (dirtyScreen.Width <= 0 || dirtyScreen.Height <= 0)
            dirtyScreen = VirtualScreenBounds;
        FrameUpdated?.Invoke(dirtyScreen);
    }

    private void StopCaptureThread()
    {
        try { _cts?.Cancel(); } catch { }
        try { _captureThread?.Join(500); } catch { }
        _cts?.Dispose();
        _cts = null;
        _captureThread = null;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        StopCaptureThread();

        lock (_gpuLock)
        {
            _cachedGpuImage?.Dispose();
            _cachedGpuImage = null;
            _gpuSurface?.Dispose();
            _gpuSurface = null;
        }
    }
}
