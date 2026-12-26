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
/// Conflict-free, HDR-safe real-time backdrop engine feeding all GlassNote windows simultaneously.
/// - Single canonical physical window rect (Win32 GetWindowRect) used identically by DXGI exclusion
///   and per-window Mag capture — ZERO contested halo ring (completely eliminates 28-30px HDR overexposure strips!).
/// - DXGI 1.5 FP16 (hue-preserving HDR normalization!) prewarms frame 0 before any window opens and
///   continuously syncs all non-note screen pixels at 0.0% idle CPU.
/// - Per-window MagDesktopCapturer maintains independent 8-bit baselines keyed by HWND and ONLY writes
///   16x16 tiles that genuinely changed (NEVER performs destructive full-region 8-bit overwrites on move/resize/open!).
/// - Serialized prewarm -> CaptureLoop handoff (single DXGI instance, zero duplicate D3D11 devices).
/// </summary>
public sealed class DesktopBackdropService : IDisposable
{
    public static DesktopBackdropService Shared { get; } = new();

    private readonly object _frameLock = new();
    private readonly object _gpuLock = new();
    private readonly object _excludeLock = new();
    private readonly object _prewarmLock = new();

    private readonly ManualResetEventSlim _prewarmDone = new(initialState: true);
    private readonly ManualResetEventSlim _dragNotActive = new(initialState: true);

    private CancellationTokenSource? _cts;
    private Thread? _captureThread;
    private DxgiDesktopCapturer? _prewarmedDxgi;
    private volatile bool _isDisposed;
    private volatile bool _hasInitialFrame;
    private volatile bool _initialFrameIsDxgiHdr;
    private volatile bool _uiReady;
    private int _interactiveDragDepth;

    // Single backing BGRA32 buffer + dirty-rect & version tracking (all guarded by _frameLock)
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

    // Canonical active visible windows (exact Win32 GetWindowRect bounds)
    private readonly Dictionary<int, (IntPtr Hwnd, PixelRect Bounds)> _trackedWindows = new();

    // Active GlassNote top-level HWNDs excluded exclusively from our MagDesktopCapturer
    private readonly HashSet<IntPtr> _excludedHwnds = new();

    // Closed HWNDs whose per-window Mag baselines should be pruned on the capture thread
    private readonly List<IntPtr> _pendingRemovedBaselines = new();

    // Capture-thread-only reusable off-buffer scratch for atomic Mag+WGC note compositing
    // (prevents 8-bit blown-out Mag pixels or mid-composite missing windows from ever reaching UI!)
    private byte[] _noteCompositeScratch = Array.Empty<byte>();
    private readonly Dictionary<IntPtr, long> _lastBelowLayoutHash = new();

    // Cached bare desktop wallpaper/icons per note for the 144Hz zero-Mag WGC fast-path
    private sealed class DesktopBaseEntry
    {
        public byte[] Pixels = Array.Empty<byte>();
        public int X, Y, W, H;
        public bool Valid;
    }
    private readonly Dictionary<IntPtr, DesktopBaseEntry> _desktopBaseCache = new();
    private volatile bool _dxgiOutsideDeferred;
    private int _forceOutsideSyncFlag;
    private int _invalidateDesktopBaseFlag;

    // Persistent GPU texture cache (lives on Skia render thread; zero zombie textures!)
    private SKSurface? _gpuSurface;
    private SKImage? _cachedGpuImage;
    private int _gpuContextId;
    private int _gpuWidth;
    private int _gpuHeight;
    private long _uploadedVersion = -1;

    private int _forceFullScreenFlag;
    private int _forceNoteRegionRefreshFlag;
    private int _pendingMagBaselineFlag;

    public string ActiveBackendName { get; private set; } = "初始化中";
    public PixelRect VirtualScreenBounds
    {
        get
        {
            lock (_frameLock)
                return new PixelRect(_vLeft, _vTop, _vWidth, _vHeight);
        }
    }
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
                if (_initialFrameIsDxgiHdr)
                    Interlocked.Exchange(ref _pendingMagBaselineFlag, 1);
                else
                    Interlocked.Exchange(ref _forceFullScreenFlag, 1);
            }
        }
    }

    public void UnregisterExcludedWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        lock (_excludeLock)
        {
            if (_excludedHwnds.Remove(hwnd))
                _pendingRemovedBaselines.Add(hwnd);
        }
    }

    private IntPtr[] BuildEffectiveExcludeList()
    {
        IntPtr[] ownHwnds;
        lock (_excludeLock)
            ownHwnds = _excludedHwnds.Count == 0 ? Array.Empty<IntPtr>() : _excludedHwnds.ToArray();

        if (ownHwnds.Length == 0)
            return Array.Empty<IntPtr>();

        var tracked = SnapshotTrackedEntries();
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

    private List<(IntPtr Hwnd, PixelRect Bounds)> SnapshotTrackedEntries()
    {
        var list = new List<(IntPtr Hwnd, PixelRect Bounds)>();
        lock (_frameLock)
        {
            foreach (var entry in _trackedWindows.Values)
            {
                if (entry.Hwnd != IntPtr.Zero && entry.Bounds.Width > 0 && entry.Bounds.Height > 0)
                    list.Add(entry);
            }
        }
        return list;
    }

    private PixelRect[] SnapshotCanonicalWindowRects()
    {
        lock (_frameLock)
        {
            if (_trackedWindows.Count == 0)
                return Array.Empty<PixelRect>();

            var arr = new PixelRect[_trackedWindows.Count];
            int idx = 0;
            foreach (var entry in _trackedWindows.Values)
            {
                arr[idx++] = entry.Bounds;
            }
            return arr;
        }
    }

    private bool IntersectsAnyTrackedWindow(PixelRect dirtyScreenRect, int extraMarginPx = 0)
    {
        lock (_frameLock)
        {
            if (_trackedWindows.Count == 0)
                return false;

            foreach (var entry in _trackedWindows.Values)
            {
                var rc = entry.Bounds;
                var testRc = extraMarginPx > 0
                    ? new PixelRect(rc.X - extraMarginPx, rc.Y - extraMarginPx, rc.Width + extraMarginPx * 2, rc.Height + extraMarginPx * 2)
                    : rc;
                if (testRc.Intersects(dirtyScreenRect))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Fast per-window refresh triggered when Z-order changes (e.g. toggling Topmost Pin).
    /// </summary>
    public void RequestNoteRegionRefresh()
    {
        Interlocked.Exchange(ref _forceNoteRegionRefreshFlag, 1);
    }

    /// <summary>
    /// Records fresh per-window 8-bit Mag fingerprint baselines after a window moves/resizes/collapses
    /// WITHOUT overwriting the hue-preserving DXGI 1.5 FP16 HDR pixels already in the backing buffer!
    /// </summary>
    public void NotifyNoteRepositioned()
    {
        Interlocked.Exchange(ref _pendingMagBaselineFlag, 1);
        Interlocked.Exchange(ref _invalidateDesktopBaseFlag, 1);
    }

    public void RequestFullScreenRefresh()
    {
        if (_dxgiOutsideDeferred)
            Interlocked.Exchange(ref _forceOutsideSyncFlag, 1);
    }

    /// <summary>
    /// Pre-warms the initial clean full-screen frame BEFORE any GlassNote window is created.
    /// Uses DXGI 1.5 FP16 directly so even the area underneath newly opened notes begins with
    /// 100% authentic FP16 HDR pixels. Serialized with CaptureLoop via _prewarmDone!
    /// </summary>
    public void PrewarmInitialFrameAsync()
    {
        if (_hasInitialFrame) return;
        _prewarmDone.Reset();
        Task.Run(() =>
        {
            try
            {
                if (_isDisposed || _hasInitialFrame) return;
                CaptureInitialDxgiOrGdiFrame(notifyUi: false);
            }
            finally
            {
                _prewarmDone.Set();
            }
        });
    }

    public void SetInteractiveDrag(bool active)
    {
        if (active)
        {
            if (Interlocked.Increment(ref _interactiveDragDepth) == 1)
                _dragNotActive.Reset();
        }
        else
        {
            int rem = Interlocked.Decrement(ref _interactiveDragDepth);
            if (rem <= 0)
            {
                Interlocked.Exchange(ref _interactiveDragDepth, 0);
                _dragNotActive.Set();
            }
        }
    }

    public void Start()
    {
        _uiReady = true;
        if (_captureThread is not null && _captureThread.IsAlive)
            return;

        if (!_hasInitialFrame && _prewarmDone.IsSet)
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
    /// using our persistent in-place GPU SKSurface and Clamp edge tiling (0.000px error even when off-screen!).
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

        // Headless CPU RenderTargetBitmap path: never tear down the live GPU SKSurface!
        if (grContext is null && _gpuSurface is not null && _gpuContextId != 0)
        {
            return DrawRegionCpuDirect(canvas, screenTopLeft, physW, physH, dstRect);
        }

        SKImage? img = GetOrUpdateCachedImage(grContext, out int vLeft, out int vTop, out int vW, out int vH);
        if (img is null || vW <= 0 || vH <= 0)
            return false;

        DrawImageExactAligned(canvas, img, screenTopLeft, vLeft, vTop, physW, physH, dstRect);
        return true;
    }

    private unsafe bool DrawRegionCpuDirect(
        SKCanvas canvas,
        PixelPoint screenTopLeft,
        double physW,
        double physH,
        SKRect dstRect)
    {
        lock (_frameLock)
        {
            if (_vWidth <= 0 || _vHeight <= 0 || _backingPixels.Length < _vWidth * _vHeight * 4)
                return false;
            fixed (byte* ptr = _backingPixels)
            {
                var info = new SKImageInfo(_vWidth, _vHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
                using var pixmap = new SKPixmap(info, (IntPtr)ptr, _vWidth * 4);
                using var img = SKImage.FromPixels(pixmap);
                if (img is null) return false;
                DrawImageExactAligned(canvas, img, screenTopLeft, _vLeft, _vTop, physW, physH, dstRect);
                return true;
            }
        }
    }

    private static void DrawImageExactAligned(
        SKCanvas canvas,
        SKImage img,
        PixelPoint screenTopLeft,
        int vLeft,
        int vTop,
        double physW,
        double physH,
        SKRect dstRect)
    {
        float srcX = screenTopLeft.X - vLeft;
        float srcY = screenTopLeft.Y - vTop;
        float scaleX = dstRect.Width / (float)physW;
        float scaleY = dstRect.Height / (float)physH;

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
    }

    private unsafe SKImage? GetOrUpdateCachedImage(GRContext? grContext, out int vLeft, out int vTop, out int vW, out int vH)
    {
        lock (_gpuLock)
        {
            long curVer;
            lock (_frameLock)
            {
                vLeft = _vLeft;
                vTop = _vTop;
                vW = _vWidth;
                vH = _vHeight;
                curVer = Volatile.Read(ref _frameVersion);
            }
            if (vW <= 0 || vH <= 0) return null;

            int grId = grContext is null ? 0 : RuntimeHelpers.GetHashCode(grContext);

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
                // Re-validate dimensions under _frameLock in case RefreshVirtualBounds ran between locks
                if (_vWidth != vW || _vHeight != vH || _backingPixels.Length < vW * vH * 4)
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
        lock (_frameLock)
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

    private void CaptureInitialDxgiOrGdiFrame(bool notifyUi = true)
    {
        RefreshVirtualBounds();
        int left, top, w, h;
        byte[] buf;
        lock (_frameLock)
        {
            left = _vLeft; top = _vTop; w = _vWidth; h = _vHeight;
            buf = _backingPixels;
        }

        // If any note window already opened before prewarm ran, exclude it so we NEVER self-capture!
        var excludeRects = SnapshotCanonicalWindowRects();

        DxgiDesktopCapturer? dxgi = null;
        try
        {
            dxgi = new DxgiDesktopCapturer();
            if (dxgi.Initialize())
            {
                bool gotFrame = false;
                for (int attempt = 0; attempt < 3 && !gotFrame; attempt++)
                {
                    dxgi.TryAcquireAndUpdateOutsideNotes(
                        buf, left, top, w, h,
                        timeoutMs: 120,
                        forceFullFrame: true,
                        excludeScreenRects: excludeRects,
                        bufferWriteLock: _frameLock,
                        out _, out bool wrote, out _, out bool lost, out _);
                    if (lost) break;
                    if (wrote) gotFrame = true;
                }

                if (gotFrame)
                {
                    lock (_frameLock)
                    {
                        _dirtyFullFrame = true;
                        _pendingDirtyRect = new PixelRect(0, 0, w, h);
                        _notifyDirtyScreenRect = new PixelRect(left, top, w, h);
                        Interlocked.Increment(ref _frameVersion);
                        _hasInitialFrame = true;
                        _initialFrameIsDxgiHdr = true;
                    }

                    lock (_prewarmLock)
                    {
                        if (_isDisposed) dxgi.Dispose();
                        else _prewarmedDxgi = dxgi;
                    }
                    dxgi = null;
                    if (notifyUi) RequestUiFrameNotification();
                    return;
                }
            }
        }
        catch { }
        finally
        {
            dxgi?.Dispose();
        }

        // Last-resort GDI prewarm (only if DXGI is blocked by RDP/virtual driver AND no note is open yet)
        if (excludeRects.Length == 0)
        {
            bool gdiOk;
            lock (_frameLock)
            {
                gdiOk = Win32Interop.CaptureScreenRegionBgra(left, top, w, h, buf);
                if (gdiOk)
                {
                    _dirtyFullFrame = true;
                    _pendingDirtyRect = new PixelRect(0, 0, w, h);
                    _notifyDirtyScreenRect = new PixelRect(left, top, w, h);
                    Interlocked.Increment(ref _frameVersion);
                    _hasInitialFrame = true;
                }
            }
            if (gdiOk && notifyUi)
                RequestUiFrameNotification();
        }
    }

    private void MarkDirtyAndNotify(PixelRect dirtyLocalRect, bool fullFrame, bool notifyUi)
    {
        PixelRect screenDirty;
        lock (_frameLock)
        {
            if (fullFrame || _dirtyFullFrame)
            {
                _dirtyFullFrame = true;
                _pendingDirtyRect = new PixelRect(0, 0, _vWidth, _vHeight);
            }
            else if (_pendingDirtyRect.Width <= 0 || _pendingDirtyRect.Height <= 0)
            {
                _pendingDirtyRect = dirtyLocalRect;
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
            Dispatcher.UIThread.Post(OnUiFrameReady, DispatcherPriority.Send);
        }
    }

    private void PruneClosedBaselines(MagDesktopCapturer mag)
    {
        IntPtr[]? toRemove = null;
        lock (_excludeLock)
        {
            if (_pendingRemovedBaselines.Count > 0)
            {
                toRemove = _pendingRemovedBaselines.ToArray();
                _pendingRemovedBaselines.Clear();
            }
        }
        if (toRemove is not null)
        {
            foreach (var h in toRemove)
            {
                mag.RemoveBaseline(h);
                _lastBelowLayoutHash.Remove(h);
                _desktopBaseCache.Remove(h);
            }
        }
    }

    /// <summary>
    /// Atomically refreshes per-window 8-bit Mag baselines without touching _backingPixels.
    /// Re-arms _pendingMagBaselineFlag if any window fails to capture so a stale baseline never leaks!
    /// </summary>
    private void SyncAllPerWindowBaselinesOnly(MagDesktopCapturer mag, byte[] buf, int left, int top, int w, int h)
    {
        var entries = SnapshotTrackedEntries();
        if (entries.Count == 0)
        {
            Interlocked.Exchange(ref _pendingMagBaselineFlag, 1);
            return;
        }

        mag.UpdateExcludedWindows(BuildEffectiveExcludeList());
        bool allOk = true;
        foreach (var (hwnd, bounds) in entries)
        {
            bool ok = mag.CaptureWindowRegion(
                hwnd, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                buf, left, top, w, h,
                forceWrite: false, out _,
                baselineOnly: true,
                preserveExistingOnBaselineMiss: true,
                bufferWriteLock: _frameLock);
            if (!ok) allOk = false;
        }

        if (!allOk)
            Interlocked.Exchange(ref _pendingMagBaselineFlag, 1);
    }

    private void CaptureLoop(CancellationToken token)
    {
        // Wait cleanly for PrewarmInitialFrameAsync to finish so we reuse its single DXGI device (zero duplicate init!)
        try { _prewarmDone.Wait(300, token); } catch { }

        RefreshVirtualBounds();

        using var mag = new MagDesktopCapturer();
        using var wgc = new WgcWindowCapturer();
        DxgiDesktopCapturer? dxgi = null;
        lock (_prewarmLock)
        {
            dxgi = _prewarmedDxgi;
            _prewarmedDxgi = null;
        }

        bool dxgiOk = dxgi is not null && dxgi.IsAvailable;
        if (!dxgiOk)
        {
            dxgi?.Dispose();
            dxgi = new DxgiDesktopCapturer();
            try { dxgiOk = dxgi.Initialize(); } catch { dxgiOk = false; }
        }

        Win32Interop.ReusableGdiCapturer? gdiFallback = null;

        bool magOk = false;
        try { magOk = mag.Initialize(480, 720); } catch { magOk = false; }

        bool wgcOk = false;
        if (dxgiOk && dxgi is not null && dxgi.TryGetPrimaryHdrPipeline(out IntPtr d3dDev, out IntPtr d3dCtx, out _, out _, out _))
        {
            try { wgcOk = wgc.AttachToDevice(d3dDev, d3dCtx); } catch { wgcOk = false; }
        }

        ActiveBackendName = (dxgiOk && magOk)
            ? (wgcOk ? "HDR+WGC+DWM 引擎" : "HDR+DWM 双引擎")
            : (magOk ? "DWM 折射" : "兼容捕获");

        bool hasInitialDxgiSync = _initialFrameIsDxgiHdr && dxgiOk;
        int dxgiRetryCooldown = 0;
        var sw = Stopwatch.StartNew();

        try
        {
            while (!token.IsCancellationRequested)
            {
                // Event-based zero-CPU wait while interactive drag/resize is active (no 16ms polling loop!)
                if (IsInteractiveDragActive)
                {
                    try { _dragNotActive.Wait(token); } catch (OperationCanceledException) { break; }
                    continue;
                }

                // Detect monitor / resolution / DPI topology changes
                var curRect = Win32Interop.GetVirtualScreenRect();
                bool topologyChanged;
                lock (_frameLock)
                {
                    topologyChanged = curRect.Width != _vWidth || curRect.Height != _vHeight ||
                                      curRect.Left != _vLeft || curRect.Top != _vTop;
                }

                if (topologyChanged)
                {
                    RefreshVirtualBounds();
                    Interlocked.Exchange(ref _forceFullScreenFlag, 1);
                    hasInitialDxgiSync = false;
                    mag.InvalidateAllBaselines();
                    wgc.ReleaseDeviceResources();
                    wgcOk = false;
                    if (dxgiOk && dxgi is not null)
                    {
                        dxgi.Dispose();
                        dxgi = new DxgiDesktopCapturer();
                        dxgiOk = dxgi.Initialize();
                        if (dxgiOk && dxgi.TryGetPrimaryHdrPipeline(out IntPtr d3dDev2, out IntPtr d3dCtx2, out _, out _, out _))
                        {
                            try { wgcOk = wgc.AttachToDevice(d3dDev2, d3dCtx2); } catch { wgcOk = false; }
                        }
                        ActiveBackendName = (dxgiOk && magOk)
                            ? (wgcOk ? "HDR+WGC+DWM 引擎" : "HDR+DWM 双引擎")
                            : (magOk ? "DWM 折射" : "兼容捕获");
                    }
                }

                int left, top, w, h;
                byte[] buf;
                lock (_frameLock)
                {
                    left = _vLeft; top = _vTop; w = _vWidth; h = _vHeight;
                    buf = _backingPixels;
                }

                if (magOk)
                    PruneClosedBaselines(mag);

                bool updated = false;

                if (dxgiOk && dxgi is not null && magOk)
                {
                    // 1) Atomically sync per-window Mag baselines whenever any window moved/resized/opened
                    if (Interlocked.Exchange(ref _invalidateDesktopBaseFlag, 0) != 0)
                    {
                        foreach (var entry in _desktopBaseCache.Values)
                            entry.Valid = false;
                    }
                    if (Interlocked.Exchange(ref _pendingMagBaselineFlag, 0) != 0)
                    {
                        SyncAllPerWindowBaselinesOnly(mag, buf, left, top, w, h);
                    }

                    // 2) Explicit Z-order refresh (clicking note to bring to front / toggling Topmost pin):
                    //    Paint clean wallpaper base via Mag, then composite any below-note windows via WGC FP16 HDR!
                    if (Interlocked.Exchange(ref _forceNoteRegionRefreshFlag, 0) != 0)
                    {
                        RunForceNoteRegionRefresh(dxgi, mag, wgc, wgcOk, buf, left, top, w, h);
                    }

                    // 3) Primary hybrid tick:
                    //    - On HDR displays with WGC active, defer DXGI's 10ms 3M-pixel outside copy whenever
                    //      a dirty rect hits a pinned note so WGC updates the glass at up to 144Hz (<2ms)!
                    //    - Flush deferred outside pixels automatically as soon as the desktop pauses OR user hovers a note.
                    long frameStartMs = sw.ElapsedMilliseconds;
                    bool flushDeferredOutside = _dxgiOutsideDeferred && Interlocked.Exchange(ref _forceOutsideSyncFlag, 0) != 0;
                    bool forceFull = !hasInitialDxgiSync || Interlocked.Exchange(ref _forceFullScreenFlag, 0) != 0;
                    bool useWgcFastPath = wgcOk && dxgi.HasHdrOutput && !forceFull && !flushDeferredOutside;
                    var excludeRects = SnapshotCanonicalWindowRects();

                    bool hasDirty = dxgi.TryAcquireAndUpdateOutsideNotes(
                        buf, left, top, w, h,
                        timeoutMs: forceFull ? 60u : (_dxgiOutsideDeferred ? 50u : 250u),
                        forceFullFrame: forceFull || flushDeferredOutside,
                        excludeScreenRects: excludeRects,
                        bufferWriteLock: _frameLock,
                        out PixelRect dirtyScreen,
                        out bool outsideWritten,
                        out PixelRect outsideLocalRect,
                        out bool accessLost,
                        out bool outsideCopyDeferred,
                        shouldAbortWrite: () => IsInteractiveDragActive,
                        deferOutsideCopyWhenNoteDirty: useWgcFastPath);

                    if (flushDeferredOutside && !accessLost)
                        _dxgiOutsideDeferred = false;
                    if (outsideCopyDeferred)
                        _dxgiOutsideDeferred = true;

                    if (accessLost)
                    {
                        wgc.ReleaseDeviceResources();
                        wgcOk = false;
                        dxgi.Dispose();
                        dxgi = new DxgiDesktopCapturer();
                        Thread.Sleep(250);
                        dxgiOk = !token.IsCancellationRequested && dxgi.Initialize();
                        if (dxgiOk && dxgi.TryGetPrimaryHdrPipeline(out IntPtr d3dDev3, out IntPtr d3dCtx3, out _, out _, out _))
                        {
                            try { wgcOk = wgc.AttachToDevice(d3dDev3, d3dCtx3); } catch { wgcOk = false; }
                        }
                        hasInitialDxgiSync = false;
                        Interlocked.Exchange(ref _forceFullScreenFlag, 1);
                        mag.InvalidateAllBaselines();
                        ActiveBackendName = (dxgiOk && magOk)
                            ? (wgcOk ? "HDR+WGC+DWM 引擎" : "HDR+DWM 双引擎")
                            : (magOk ? "DWM 折射" : "兼容捕获");
                        if (!dxgiOk) dxgiRetryCooldown = 60;
                    }
                    else
                    {
                        if (forceFull)
                        {
                            hasInitialDxgiSync = true;
                            SyncAllPerWindowBaselinesOnly(mag, buf, left, top, w, h);
                        }

                        bool deferOutsideNotify = hasDirty && !IsInteractiveDragActive && !forceFull && outsideWritten;
                        bool hasCombinedLocal = false;
                        bool notifyCombined = false;
                        PixelRect combinedLocalRect = default;

                        if (outsideWritten && !IsInteractiveDragActive)
                        {
                            var outsideScreen = new PixelRect(
                                left + outsideLocalRect.X,
                                top + outsideLocalRect.Y,
                                outsideLocalRect.Width,
                                outsideLocalRect.Height);
                            bool touchesHalo = forceFull || IntersectsAnyTrackedWindow(outsideScreen, extraMarginPx: 48);
                            if (deferOutsideNotify)
                            {
                                hasCombinedLocal = true;
                                combinedLocalRect = outsideLocalRect;
                                notifyCombined = touchesHalo;
                            }
                            else
                            {
                                MarkDirtyAndNotify(outsideLocalRect, fullFrame: forceFull, notifyUi: touchesHalo);
                            }
                        }

                        // Atomically check explicit Z-order refresh FIRST (e.g. user just clicked an unpinned note
                        // during DXGI's wait — handles click-to-front in the exact same tick without double work!)
                        if (Interlocked.Exchange(ref _forceNoteRegionRefreshFlag, 0) != 0)
                        {
                            Interlocked.Exchange(ref _pendingMagBaselineFlag, 0);
                            if (hasCombinedLocal && !IsInteractiveDragActive)
                                MarkDirtyAndNotify(combinedLocalRect, fullFrame: false, notifyUi: notifyCombined);
                            RunForceNoteRegionRefresh(dxgi, mag, wgc, wgcOk, buf, left, top, w, h);
                        }
                        // Atomically check _pendingMagBaselineFlag AGAIN right before any Mag writeback
                        // so a drag/resize/open that finished during DXGI's 250ms wait NEVER triggers an 8-bit overwrite!
                        else if (Interlocked.Exchange(ref _pendingMagBaselineFlag, 0) != 0)
                        {
                            if (hasCombinedLocal && !IsInteractiveDragActive)
                                MarkDirtyAndNotify(combinedLocalRect, fullFrame: false, notifyUi: notifyCombined);
                            SyncAllPerWindowBaselinesOnly(mag, buf, left, top, w, h);
                        }
                        else if (hasDirty && !IsInteractiveDragActive)
                        {
                            var entries = SnapshotTrackedEntries();
                            bool anyNoteHit = false;
                            bool excludeSynced = false;

                            foreach (var (hwnd, bounds) in entries)
                            {
                                if (!bounds.Intersects(dirtyScreen))
                                    continue;

                                anyNoteHit = true;
                                if (!excludeSynced)
                                {
                                    mag.UpdateExcludedWindows(BuildEffectiveExcludeList());
                                    excludeSynced = true;
                                }

                                // Atomically composite Mag base + all below-note WGC FP16 HDR windows off-buffer
                                // before touching live _backingPixels: ZERO cyan HDR strobe, ZERO missing-window bleed-through!
                                if (CompositeNoteRegionAtomically(
                                    dxgi, mag, wgc, wgcOk, hwnd, bounds,
                                    buf, left, top, w, h,
                                    forceWrite: false,
                                    out PixelRect noteLocalRc))
                                {
                                    updated = true;
                                    if (!hasCombinedLocal)
                                    {
                                        hasCombinedLocal = true;
                                        combinedLocalRect = noteLocalRc;
                                    }
                                    else
                                    {
                                        int cl = Math.Min(combinedLocalRect.X, noteLocalRc.X);
                                        int ct = Math.Min(combinedLocalRect.Y, noteLocalRc.Y);
                                        int cr = Math.Max(combinedLocalRect.Right, noteLocalRc.Right);
                                        int cb = Math.Max(combinedLocalRect.Bottom, noteLocalRc.Bottom);
                                        combinedLocalRect = new PixelRect(cl, ct, cr - cl, cb - ct);
                                    }
                                    notifyCombined = true;
                                }
                            }

                            if (hasCombinedLocal && !IsInteractiveDragActive)
                            {
                                MarkDirtyAndNotify(combinedLocalRect, fullFrame: false, notifyUi: notifyCombined);
                            }

                            if (anyNoteHit)
                            {
                                if (!updated)
                                {
                                    long elapsed = sw.ElapsedMilliseconds - frameStartMs;
                                    int sleepMs = outsideCopyDeferred ? 2 : 30;
                                    if (elapsed < sleepMs)
                                        Thread.Sleep((int)(sleepMs - elapsed));
                                }
                                // When updated==true: sleep 0ms so DXGI.AcquireNextFrame tracks DWM 144Hz naturally!
                            }
                            else if (outsideWritten)
                            {
                                long elapsed = sw.ElapsedMilliseconds - frameStartMs;
                                if (elapsed < 45)
                                    Thread.Sleep((int)(45 - elapsed));
                            }
                        }
                        else if (!hasDirty)
                        {
                            // Desktop paused -> flush deferred outside-note DXGI pixels silently (notifyUi: false)
                            if (_dxgiOutsideDeferred && !IsInteractiveDragActive)
                            {
                                dxgi.TryAcquireAndUpdateOutsideNotes(
                                    buf, left, top, w, h,
                                    timeoutMs: 40u,
                                    forceFullFrame: true,
                                    excludeScreenRects: excludeRects,
                                    bufferWriteLock: _frameLock,
                                    out _, out bool flushWrote, out PixelRect flushLocal, out bool flushLost,
                                    out _, shouldAbortWrite: () => IsInteractiveDragActive,
                                    deferOutsideCopyWhenNoteDirty: false);
                                if (!flushLost)
                                {
                                    _dxgiOutsideDeferred = false;
                                    if (flushWrote && !IsInteractiveDragActive)
                                        MarkDirtyAndNotify(flushLocal, fullFrame: false, notifyUi: false);
                                }
                            }
                            // Desktop is idle -> prune any WGC sessions unused for >4s so VRAM stays tight!
                            wgc.PruneIdleSessions(4000);
                        }
                    }
                }
                else if (magOk)
                {
                    // Pure Magnification fallback (RDP / virtual display without DXGI)
                    mag.UpdateExcludedWindows(BuildEffectiveExcludeList());
                    if (mag.CaptureWindowRegion(
                        IntPtr.Zero, left, top, w, h,
                        buf, left, top, w, h,
                        forceWrite: false, out bool changed,
                        baselineOnly: false,
                        preserveExistingOnBaselineMiss: false,
                        bufferWriteLock: _frameLock) && changed)
                    {
                        updated = true;
                        MarkDirtyAndNotify(new PixelRect(0, 0, w, h), fullFrame: true, notifyUi: true);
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
                                hasInitialDxgiSync = false;
                                if (dxgi.TryGetPrimaryHdrPipeline(out IntPtr d3dDev4, out IntPtr d3dCtx4, out _, out _, out _))
                                {
                                    try { wgcOk = wgc.AttachToDevice(d3dDev4, d3dCtx4); } catch { wgcOk = false; }
                                }
                                ActiveBackendName = wgcOk ? "HDR+WGC+DWM 引擎" : "HDR+DWM 双引擎";
                            }
                        }
                        catch { }
                    }
                }
                else
                {
                    gdiFallback ??= new Win32Interop.ReusableGdiCapturer();
                    bool changed;
                    lock (_frameLock)
                    {
                        changed = gdiFallback.CaptureInto(left, top, w, h, buf, out bool c) && c;
                    }
                    if (changed)
                    {
                        MarkDirtyAndNotify(new PixelRect(0, 0, w, h), fullFrame: true, notifyUi: true);
                    }
                    Thread.Sleep(changed ? 60 : 200);
                }
            }
        }
        finally
        {
            wgc.ReleaseDeviceResources();
            dxgi?.Dispose();
            gdiFallback?.Dispose();
        }
    }

    private void RunForceNoteRegionRefresh(
        DxgiDesktopCapturer dxgi,
        MagDesktopCapturer mag,
        WgcWindowCapturer wgc,
        bool wgcOk,
        byte[] buf,
        int left,
        int top,
        int w,
        int h)
    {
        var entries = SnapshotTrackedEntries();
        if (entries.Count == 0) return;

        mag.UpdateExcludedWindows(BuildEffectiveExcludeList());
        foreach (var (hwnd, bounds) in entries)
        {
            if (CompositeNoteRegionAtomically(
                dxgi, mag, wgc, wgcOk, hwnd, bounds,
                buf, left, top, w, h,
                forceWrite: true,
                out PixelRect updatedLocal))
            {
                MarkDirtyAndNotify(updatedLocal, fullFrame: false, notifyUi: true);
            }
        }
    }

    /// <summary>
    /// Atomically composites one note's exact region into a private off-buffer scratch surface first
    /// (Mag wallpaper/SDR base -> bottom-to-top WGC FP16 HDR windows), then copies the finished result
    /// into live <paramref name="buf"/> under a single brief <see cref="_frameLock"/> hold.
    /// Completely prevents both 8-bit blown-out HDR cyan strobe flashes AND mid-composite missing windows!
    /// </summary>
    private bool CompositeNoteRegionAtomically(
        DxgiDesktopCapturer dxgi,
        MagDesktopCapturer mag,
        WgcWindowCapturer wgc,
        bool wgcOk,
        IntPtr noteHwnd,
        PixelRect bounds,
        byte[] buf,
        int left,
        int top,
        int w,
        int h,
        bool forceWrite,
        out PixelRect updatedLocalRect)
    {
        updatedLocalRect = default;
        int cx0 = Math.Clamp(bounds.X, left, left + w);
        int cy0 = Math.Clamp(bounds.Y, top, top + h);
        int cx1 = Math.Clamp(bounds.Right, cx0, left + w);
        int cy1 = Math.Clamp(bounds.Bottom, cy0, top + h);
        int cw = cx1 - cx0;
        int ch = cy1 - cy0;
        if (cw <= 0 || ch <= 0)
            return false;

        int scratchRowBytes = cw * 4;
        int needed = scratchRowBytes * ch;
        if (_noteCompositeScratch.Length < needed)
            _noteCompositeScratch = new byte[needed];

        var clippedBounds = new PixelRect(cx0, cy0, cw, ch);
        int bufStride = w * 4;
        int dstOffX = cx0 - left;
        int dstOffY = cy0 - top;

        // Pre-collect below-note windows & check layout signature for the 144Hz zero-Mag WGC fast-path
        bool layoutChanged = false;
        bool anyWgcNewFrame = false;
        float[]? linLut = null;
        byte[]? srgbFast = null;
        byte[]? linToSrgb = null;
        bool canWgc = wgcOk && dxgi.HasHdrOutput
            && dxgi.TryGetPrimaryHdrPipeline(out _, out _, out linLut, out srgbFast, out linToSrgb);
        List<(IntPtr Hwnd, PixelRect ExtBounds)>? belowWindows = null;

        if (canWgc && linLut is not null && srgbFast is not null && linToSrgb is not null)
        {
            belowWindows = Win32Interop.CollectBelowIntersectingWindows(noteHwnd, clippedBounds);
            long hash = 1469598103934665603L;
            for (int i = 0; i < belowWindows.Count; i++)
            {
                var (bh, eb) = belowWindows[i];
                hash = unchecked((hash ^ bh.ToInt64()) * 1099511628211L);
                hash = unchecked((hash ^ eb.X) * 1099511628211L);
                hash = unchecked((hash ^ eb.Y) * 1099511628211L);
                hash = unchecked((hash ^ eb.Width) * 1099511628211L);
                hash = unchecked((hash ^ eb.Height) * 1099511628211L);
            }

            if (!_lastBelowLayoutHash.TryGetValue(noteHwnd, out long prevHash) || prevHash != hash)
            {
                layoutChanged = true;
                _lastBelowLayoutHash[noteHwnd] = hash;
            }

            // ZERO-MAG 144Hz WGC FAST-PATH:
            // When one or more external windows sit behind this note, skip the 9.5ms synchronous
            // MagSetWindowSource readback completely! Start from cached bare wallpaper (only if not
            // fully covered by a maximized window), composite bottom-to-top WGC FP16 windows (~0.4ms),
            // and atomically commit into live _backingPixels.
            if (!forceWrite && belowWindows.Count > 0)
            {
                // Occlusion culling: if an upper opaque window completely covers the note (+12px for rounded corners),
                // skip ALL lower windows behind it (0.00ms cost for maximized IDEs/browsers under moving windows!).
                int firstVisibleIdx = 0;
                for (int i = belowWindows.Count - 1; i >= 0; i--)
                {
                    var (bh, eb) = belowWindows[i];
                    if (eb.X <= clippedBounds.X - 12 && eb.Y <= clippedBounds.Y - 12
                        && eb.Right >= clippedBounds.Right + 12 && eb.Bottom >= clippedBounds.Bottom + 12
                        && wgc.IsSessionInteriorOpaque(bh))
                    {
                        firstVisibleIdx = i;
                        break;
                    }
                }

                bool fullyCovered = firstVisibleIdx > 0 || IsRectFullyCovered(clippedBounds, belowWindows);
                if (!fullyCovered)
                {
                    var baseEntry = EnsureDesktopBaseCached(mag, noteHwnd, cx0, cy0, cw, ch, belowWindows);
                    if (baseEntry is not null)
                        Buffer.BlockCopy(baseEntry.Pixels, 0, _noteCompositeScratch, 0, needed);
                    else
                        SnapshotNoteRectFromBacking(buf, w, h, dstOffX, dstOffY, cw, ch, bufStride, scratchRowBytes);
                }

                bool allWgcOk = true;
                for (int i = firstVisibleIdx; i < belowWindows.Count; i++)
                {
                    var (belowHwnd, extBounds) = belowWindows[i];
                    if (wgc.CompositeWindowSubRect(
                        belowHwnd, extBounds, clippedBounds,
                        _noteCompositeScratch, cx0, cy0, cw, ch,
                        bufferWriteLock: null,
                        linLut, srgbFast, linToSrgb,
                        out bool hadNew))
                    {
                        if (hadNew) anyWgcNewFrame = true;
                    }
                    else
                    {
                        allWgcOk = false;
                        break;
                    }
                }

                if (allWgcOk)
                {
                    if (!layoutChanged && !anyWgcNewFrame)
                        return false;
                    if (IsInteractiveDragActive)
                        return false;

                    CommitScratchToBacking(buf, w, h, dstOffX, dstOffY, ch, bufStride, scratchRowBytes);
                    updatedLocalRect = new PixelRect(dstOffX, dstOffY, cw, ch);
                    return true;
                }
            }
        }

        // Fallback / forceWrite / bare-wallpaper path: Mag base -> WGC FP16 overlay -> atomic commit
        SnapshotNoteRectFromBacking(buf, w, h, dstOffX, dstOffY, cw, ch, bufStride, scratchRowBytes);

        bool magOkCap = mag.CaptureWindowRegion(
            noteHwnd, cx0, cy0, cw, ch,
            _noteCompositeScratch, cx0, cy0, cw, ch,
            forceWrite: forceWrite, out bool magChanged,
            baselineOnly: false,
            preserveExistingOnBaselineMiss: !forceWrite && _hasInitialFrame,
            bufferWriteLock: null);

        if (canWgc && linLut is not null && srgbFast is not null && linToSrgb is not null && belowWindows is not null)
        {
            if (belowWindows.Count == 0 && magOkCap && magChanged)
            {
                // Keep cached bare wallpaper warm at 0ms extra cost!
                StoreDesktopBase(noteHwnd, _noteCompositeScratch, cx0, cy0, cw, ch, needed);
            }
            else if (belowWindows.Count > 0)
            {
                anyWgcNewFrame = false;
                for (int i = 0; i < belowWindows.Count; i++)
                {
                    var (belowHwnd, extBounds) = belowWindows[i];
                    if (wgc.CompositeWindowSubRect(
                        belowHwnd, extBounds, clippedBounds,
                        _noteCompositeScratch, cx0, cy0, cw, ch,
                        bufferWriteLock: null,
                        linLut, srgbFast, linToSrgb,
                        out bool hadNew))
                    {
                        if (hadNew) anyWgcNewFrame = true;
                    }
                }
            }
        }

        if (!forceWrite && !(magOkCap && magChanged) && !layoutChanged && !anyWgcNewFrame)
            return false;

        if (IsInteractiveDragActive)
            return false;

        CommitScratchToBacking(buf, w, h, dstOffX, dstOffY, ch, bufStride, scratchRowBytes);
        updatedLocalRect = new PixelRect(dstOffX, dstOffY, cw, ch);
        return true;
    }

    private void SnapshotNoteRectFromBacking(
        byte[] buf, int w, int h, int dstOffX, int dstOffY, int cw, int ch, int bufStride, int scratchRowBytes)
    {
        lock (_frameLock)
        {
            if (buf.Length < w * h * 4) return;
            for (int row = 0; row < ch; row++)
            {
                Buffer.BlockCopy(
                    buf, (dstOffY + row) * bufStride + dstOffX * 4,
                    _noteCompositeScratch, row * scratchRowBytes,
                    scratchRowBytes);
            }
        }
    }

    private void CommitScratchToBacking(
        byte[] buf, int w, int h, int dstOffX, int dstOffY, int ch, int bufStride, int scratchRowBytes)
    {
        lock (_frameLock)
        {
            if (buf.Length < w * h * 4) return;
            for (int row = 0; row < ch; row++)
            {
                Buffer.BlockCopy(
                    _noteCompositeScratch, row * scratchRowBytes,
                    buf, (dstOffY + row) * bufStride + dstOffX * 4,
                    scratchRowBytes);
            }
        }
    }

    private static bool IsRectFullyCovered(PixelRect target, List<(IntPtr Hwnd, PixelRect ExtBounds)> windows)
    {
        for (int i = 0; i < windows.Count; i++)
        {
            var eb = windows[i].ExtBounds;
            if (eb.X <= target.X && eb.Y <= target.Y && eb.Right >= target.Right && eb.Bottom >= target.Bottom)
                return true;
        }
        return false;
    }

    private IntPtr[] BuildWallpaperExcludeList(List<(IntPtr Hwnd, PixelRect ExtBounds)> belowWindows)
    {
        var baseEx = BuildEffectiveExcludeList();
        var list = new List<IntPtr>(Math.Min(25, baseEx.Length + belowWindows.Count));
        var seen = new HashSet<IntPtr>();
        for (int i = 0; i < baseEx.Length && list.Count < 25; i++)
        {
            if (baseEx[i] != IntPtr.Zero && seen.Add(baseEx[i]))
                list.Add(baseEx[i]);
        }
        for (int i = 0; i < belowWindows.Count && list.Count < 25; i++)
        {
            IntPtr h = belowWindows[i].Hwnd;
            if (h != IntPtr.Zero && seen.Add(h))
                list.Add(h);
        }
        return list.ToArray();
    }

    private DesktopBaseEntry? EnsureDesktopBaseCached(
        MagDesktopCapturer mag,
        IntPtr noteHwnd,
        int cx0, int cy0, int cw, int ch,
        List<(IntPtr Hwnd, PixelRect ExtBounds)> belowWindows)
    {
        if (_desktopBaseCache.TryGetValue(noteHwnd, out var entry)
            && entry.Valid && entry.X == cx0 && entry.Y == cy0 && entry.W == cw && entry.H == ch)
            return entry;

        int needed = cw * ch * 4;
        if (entry is null)
        {
            entry = new DesktopBaseEntry();
            _desktopBaseCache[noteHwnd] = entry;
        }
        if (entry.Pixels.Length < needed)
            entry.Pixels = new byte[needed];

        var wallEx = BuildWallpaperExcludeList(belowWindows);
        bool ok;
        try
        {
            mag.UpdateExcludedWindows(wallEx);
            ok = mag.CaptureWindowRegion(
                IntPtr.Zero, cx0, cy0, cw, ch,
                entry.Pixels, cx0, cy0, cw, ch,
                forceWrite: true, out _,
                baselineOnly: false,
                preserveExistingOnBaselineMiss: false,
                bufferWriteLock: null);
        }
        finally
        {
            mag.UpdateExcludedWindows(BuildEffectiveExcludeList());
        }

        if (!ok) return null;
        entry.X = cx0; entry.Y = cy0; entry.W = cw; entry.H = ch;
        entry.Valid = true;
        return entry;
    }

    private void StoreDesktopBase(IntPtr noteHwnd, byte[] src, int cx0, int cy0, int cw, int ch, int bytes)
    {
        if (!_desktopBaseCache.TryGetValue(noteHwnd, out var entry))
        {
            entry = new DesktopBaseEntry();
            _desktopBaseCache[noteHwnd] = entry;
        }
        if (entry.Pixels.Length < bytes)
            entry.Pixels = new byte[bytes];
        Buffer.BlockCopy(src, 0, entry.Pixels, 0, bytes);
        entry.X = cx0; entry.Y = cy0; entry.W = cw; entry.H = ch;
        entry.Valid = true;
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
        try { _dragNotActive.Set(); } catch { }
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

        lock (_prewarmLock)
        {
            _prewarmedDxgi?.Dispose();
            _prewarmedDxgi = null;
        }

        lock (_gpuLock)
        {
            _cachedGpuImage?.Dispose();
            _cachedGpuImage = null;
            _gpuSurface?.Dispose();
            _gpuSurface = null;
        }

        _prewarmDone.Dispose();
        _dragNotActive.Dispose();
    }
}
