using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;

namespace GlassNote.Services;

/// <summary>
/// Shared real-time backdrop service feeding all GlassNote windows simultaneously.
/// - Live Cross-App Mode (default): DXGI Desktop Duplication GPU capture (with GDI BitBlt fallback),
///   paired with WDA_EXCLUDEFROMCAPTURE so notes refract desktop + CLion + browsers + video at 60/120fps.
/// - Screenshot-Friendly Mode (AllowScreenCapture = true): renders the user's real Windows desktop wallpaper
///   at 0% CPU so screen capture tools (WeChat/OBS/Snipping Tool) can capture notes cleanly.
/// </summary>
public sealed class DesktopBackdropService : IDisposable
{
    public static DesktopBackdropService Shared { get; } = new();

    private readonly object _frameLock = new();
    private CancellationTokenSource? _cts;
    private Thread? _captureThread;
    private volatile bool _allowScreenCapture;
    private volatile bool _hasPendingUpload;
    private volatile bool _isDisposed;

    // Double-buffered BGRA32 staging: worker thread writes _workerPixels completely lock-free,
    // then atomically publishes into _publishedPixels under a tiny <0.5ms lock.
    private byte[] _publishedPixels = Array.Empty<byte>();
    private byte[] _workerPixels = Array.Empty<byte>();
    private int _vLeft;
    private int _vTop;
    private int _vWidth;
    private int _vHeight;
    private int _uiDispatchPending;

    private WriteableBitmap? _liveBitmap;
    private Bitmap? _wallpaperBitmap;
    private string? _loadedWallpaperPath;
    private bool _hasFrozenLiveSnapshot;

    public string ActiveBackendName { get; private set; } = "Initializing";
    public bool AllowScreenCapture => _allowScreenCapture;
    public PixelRect VirtualScreenBounds => new(_vLeft, _vTop, _vWidth, _vHeight);

    /// <summary>Raised on the UI thread whenever a new desktop/app frame is ready for refraction.</summary>
    public event Action? FrameUpdated;

    private DesktopBackdropService()
    {
        RefreshVirtualBounds();
    }

    public void Start(bool allowScreenCapture)
    {
        _allowScreenCapture = allowScreenCapture;
        if (allowScreenCapture)
        {
            _hasFrozenLiveSnapshot = false;
            LoadWallpaperBackdrop();
            ActiveBackendName = "壁纸真折射 (允许截屏)";
            Dispatcher.UIThread.Post(() => FrameUpdated?.Invoke(), DispatcherPriority.Render);
            return;
        }

        _hasFrozenLiveSnapshot = false;
        if (_captureThread is not null && _captureThread.IsAlive)
            return;

        // Grab an immediate initial synchronous GDI frame so the very first rendered frame already refracts the desktop!
        CaptureInitialGdiFrame();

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

    public void SetAllowScreenCapture(bool allow)
    {
        if (_allowScreenCapture == allow) return;
        _allowScreenCapture = allow;

        if (allow)
        {
            // Stop live DXGI capture first, then KEEP the last clean cross-app frame frozen!
            // That way enabling screenshot mode preserves the exact full Liquid Glass refraction over CLion/apps/desktop!
            StopCaptureThread();
            if (_hasPendingUpload && Dispatcher.UIThread.CheckAccess())
                UploadStagingToLiveBitmap();

            if (_liveBitmap is not null && _vWidth > 0 && _vHeight > 0)
            {
                _hasFrozenLiveSnapshot = true;
                ActiveBackendName = "锁帧跨 App 真折射 (允许截屏)";
            }
            else
            {
                _hasFrozenLiveSnapshot = false;
                LoadWallpaperBackdrop();
                ActiveBackendName = "壁纸真折射 (允许截屏)";
            }
            Dispatcher.UIThread.Post(() => FrameUpdated?.Invoke(), DispatcherPriority.Render);
        }
        else
        {
            _hasFrozenLiveSnapshot = false;
            Start(false);
        }
    }

    /// <summary>Returns the current GPU-ready backdrop bitmap and its virtual-screen pixel bounds.</summary>
    public bool TryGetBackdrop(out Bitmap? bitmap, out PixelRect virtualBounds, out bool isWallpaperStretch)
    {
        if (_allowScreenCapture && !_hasFrozenLiveSnapshot)
        {
            if (_wallpaperBitmap is null) LoadWallpaperBackdrop();
            bitmap = _wallpaperBitmap;
            virtualBounds = VirtualScreenBounds;
            isWallpaperStretch = true;
            return bitmap is not null;
        }

        if (_hasPendingUpload)
        {
            UploadStagingToLiveBitmap();
        }

        bitmap = _liveBitmap;
        virtualBounds = new PixelRect(_vLeft, _vTop, _vWidth, _vHeight);
        isWallpaperStretch = false;
        return bitmap is not null && _vWidth > 0 && _vHeight > 0;
    }

    /// <summary>
    /// Fast 16-point Rec.709 luminance probe (0.0 dark .. 1.0 bright) for adaptive text contrast.
    /// Works identically in both live DXGI mode and screenshot mode (frozen snapshot or wallpaper).
    /// </summary>
    public double SampleRegionLuminance(PixelRect screenRegion)
    {
        lock (_frameLock)
        {
            if (_publishedPixels.Length == 0 || _vWidth <= 0 || _vHeight <= 0)
                return 0.5;

            int x0 = Math.Clamp(screenRegion.X - _vLeft, 0, _vWidth - 1);
            int y0 = Math.Clamp(screenRegion.Y - _vTop, 0, _vHeight - 1);
            int x1 = Math.Clamp(screenRegion.Right - _vLeft, 0, _vWidth - 1);
            int y1 = Math.Clamp(screenRegion.Bottom - _vTop, 0, _vHeight - 1);
            if (x1 <= x0 || y1 <= y0) return 0.5;

            double sum = 0;
            int count = 0;
            for (int gy = 1; gy <= 4; gy++)
            {
                int py = y0 + (y1 - y0) * gy / 5;
                int rowOffset = py * _vWidth * 4;
                for (int gx = 1; gx <= 4; gx++)
                {
                    int px = x0 + (x1 - x0) * gx / 5;
                    int idx = rowOffset + px * 4;
                    if (idx + 2 >= _publishedPixels.Length) continue;
                    byte b = _publishedPixels[idx];
                    byte g = _publishedPixels[idx + 1];
                    byte r = _publishedPixels[idx + 2];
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
                _publishedPixels = new byte[w * h * 4];
                _workerPixels = new byte[w * h * 4];
            }
        }
    }

    private void CaptureInitialGdiFrame()
    {
        RefreshVirtualBounds();
        int left, top, w, h;
        byte[] target;
        lock (_frameLock)
        {
            left = _vLeft; top = _vTop; w = _vWidth; h = _vHeight;
            target = _workerPixels;
        }

        if (Win32Interop.CaptureScreenRegionBgra(left, top, w, h, target))
        {
            PublishWorkerBuffer(target);
        }
        if (_hasPendingUpload && Dispatcher.UIThread.CheckAccess())
        {
            UploadStagingToLiveBitmap();
        }
    }

    private void PublishWorkerBuffer(byte[] workerBuf)
    {
        lock (_frameLock)
        {
            if (_publishedPixels.Length == workerBuf.Length)
            {
                Buffer.BlockCopy(workerBuf, 0, _publishedPixels, 0, workerBuf.Length);
                _hasPendingUpload = true;
            }
        }
    }

    private void CaptureLoop(CancellationToken token)
    {
        bool hdrEnabled = Win32Interop.IsWindowsHdrEnabled();
        DxgiDesktopCapturer? dxgi = hdrEnabled ? null : new DxgiDesktopCapturer();
        bool useDxgi = false;
        if (!hdrEnabled && dxgi is not null)
        {
            try { useDxgi = dxgi.Initialize(); } catch { useDxgi = false; }
        }

        ActiveBackendName = hdrEnabled
            ? "HDR 无损色调映射 (DWM)"
            : (useDxgi ? "DXGI Desktop Duplication (GPU)" : "DWM 无损捕获");

        int dxgiRetryCooldown = 0;
        var sw = Stopwatch.StartNew();
        long lastNotifyMs = 0;
        byte[] gdiScratch = Array.Empty<byte>();

        try
        {
            while (!token.IsCancellationRequested && !_allowScreenCapture)
            {
                var curRect = Win32Interop.GetVirtualScreenRect();
                if (curRect.Width != _vWidth || curRect.Height != _vHeight || curRect.Left != _vLeft || curRect.Top != _vTop)
                {
                    RefreshVirtualBounds();
                    if (useDxgi && dxgi is not null)
                    {
                        dxgi.Dispose();
                        dxgi = new DxgiDesktopCapturer();
                        useDxgi = dxgi.Initialize();
                        ActiveBackendName = useDxgi ? "DXGI Desktop Duplication (GPU)" : "DWM 无损捕获";
                    }
                }

                int left, top, w, h;
                byte[] workBuf;
                lock (_frameLock)
                {
                    left = _vLeft; top = _vTop; w = _vWidth; h = _vHeight;
                    workBuf = _workerPixels;
                }

                bool updated = false;

                if (useDxgi && dxgi is not null)
                {
                    // Completely lock-free DXGI acquire + GPU staging copy + pixel-diff check!
                    updated = dxgi.TryCaptureUpdates(workBuf, left, top, w, h, 80, out bool accessLost);

                    if (accessLost)
                    {
                        dxgi.Dispose();
                        dxgi = new DxgiDesktopCapturer();
                        Thread.Sleep(250);
                        useDxgi = !token.IsCancellationRequested && dxgi.Initialize();
                        ActiveBackendName = useDxgi ? "DXGI Desktop Duplication (GPU)" : "DWM 无损捕获";
                        if (useDxgi)
                        {
                            CaptureInitialGdiFrame();
                            updated = true;
                        }
                        else
                        {
                            dxgiRetryCooldown = 120;
                        }
                    }
                }
                else
                {
                    // HDR-safe DWM tone-mapped capture with pixel-diff gating (0 redundant UI redraws when idle)
                    if (gdiScratch.Length != workBuf.Length)
                        gdiScratch = new byte[workBuf.Length];

                    if (Win32Interop.CaptureScreenRegionBgra(left, top, w, h, gdiScratch) &&
                        Win32Interop.HasBufferChanged(gdiScratch, workBuf, w, h))
                    {
                        Buffer.BlockCopy(gdiScratch, 0, workBuf, 0, workBuf.Length);
                        updated = true;
                    }
                    Thread.Sleep(updated ? 45 : 95);

                    if (!hdrEnabled && dxgi is not null && --dxgiRetryCooldown <= 0)
                    {
                        dxgiRetryCooldown = 120;
                        try
                        {
                            if (dxgi.Initialize())
                            {
                                useDxgi = true;
                                ActiveBackendName = "DXGI Desktop Duplication (GPU)";
                            }
                        }
                        catch { }
                    }
                }

                if (updated)
                {
                    PublishWorkerBuffer(workBuf);
                    long now = sw.ElapsedMilliseconds;
                    // Throttle UI notifications (~30-40 Hz max) and never pile up duplicate dispatches
                    if (now - lastNotifyMs >= 28 && Interlocked.CompareExchange(ref _uiDispatchPending, 1, 0) == 0)
                    {
                        lastNotifyMs = now;
                        Dispatcher.UIThread.Post(OnUiFrameReady, DispatcherPriority.Background);
                    }
                }
            }
        }
        finally
        {
            dxgi?.Dispose();
        }
    }

    private void OnUiFrameReady()
    {
        Interlocked.Exchange(ref _uiDispatchPending, 0);
        if (_isDisposed || _allowScreenCapture) return;
        UploadStagingToLiveBitmap();
        FrameUpdated?.Invoke();
    }

    private unsafe void UploadStagingToLiveBitmap()
    {
        if (!Dispatcher.UIThread.CheckAccess()) return;

        lock (_frameLock)
        {
            if (_vWidth <= 0 || _vHeight <= 0 || _publishedPixels.Length < _vWidth * _vHeight * 4)
                return;

            if (_liveBitmap is null || _liveBitmap.PixelSize.Width != _vWidth || _liveBitmap.PixelSize.Height != _vHeight)
            {
                _liveBitmap?.Dispose();
                _liveBitmap = new WriteableBitmap(
                    new PixelSize(_vWidth, _vHeight),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    AlphaFormat.Opaque);
            }

            using var fb = _liveBitmap.Lock();
            int rowBytes = _vWidth * 4;
            fixed (byte* srcBase = _publishedPixels)
            {
                byte* dstBase = (byte*)fb.Address;
                if (fb.RowBytes == rowBytes)
                {
                    Buffer.MemoryCopy(srcBase, dstBase, (long)rowBytes * _vHeight, (long)rowBytes * _vHeight);
                }
                else
                {
                    for (int y = 0; y < _vHeight; y++)
                    {
                        Buffer.MemoryCopy(srcBase + (long)y * rowBytes, dstBase + (long)y * fb.RowBytes, rowBytes, rowBytes);
                    }
                }
            }
            _hasPendingUpload = false;
        }
    }

    private unsafe void LoadWallpaperBackdrop()
    {
        RefreshVirtualBounds();
        int targetW = Math.Max(1, _vWidth);
        int targetH = Math.Max(1, _vHeight);

        try
        {
            string? path = Win32Interop.GetCurrentWallpaperPath();
            if (!string.IsNullOrEmpty(path) && path != _loadedWallpaperPath && File.Exists(path))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var decoded = SKBitmap.Decode(fs);
                if (decoded is not null && decoded.Width > 0 && decoded.Height > 0)
                {
                    var scaledInfo = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Opaque);
                    using var scaled = new SKBitmap(scaledInfo);
                    // UniformToFill crop+scale so wallpaper matches Windows desktop 1:1 with zero black bars or InvalidScale!
                    float srcAspect = decoded.Width / (float)decoded.Height;
                    float dstAspect = targetW / (float)targetH;
                    SKRect srcRect;
                    if (srcAspect > dstAspect)
                    {
                        float cropW = decoded.Height * dstAspect;
                        float dx = (decoded.Width - cropW) * 0.5f;
                        srcRect = new SKRect(dx, 0, dx + cropW, decoded.Height);
                    }
                    else
                    {
                        float cropH = decoded.Width / dstAspect;
                        float dy = (decoded.Height - cropH) * 0.5f;
                        srcRect = new SKRect(0, dy, decoded.Width, dy + cropH);
                    }

                    using (var canvas = new SKCanvas(scaled))
                    using (var paint = new SKPaint { IsAntialias = true })
                    {
                        canvas.DrawBitmap(decoded, srcRect, new SKRect(0, 0, targetW, targetH), paint);
                    }

                    // Populate _publishedPixels so luminance sampling is 100% accurate in wallpaper mode too!
                    int byteCount = targetW * targetH * 4;
                    lock (_frameLock)
                    {
                        if (_publishedPixels.Length == byteCount)
                        {
                            fixed (byte* dst = _publishedPixels)
                            {
                                Buffer.MemoryCopy((void*)scaled.GetPixels(), dst, byteCount, byteCount);
                            }
                        }
                    }

                    using var img = SKImage.FromBitmap(scaled);
                    using var encoded = img.Encode(SKEncodedImageFormat.Jpeg, 92);
                    using var ms = new MemoryStream(encoded.ToArray());
                    _wallpaperBitmap?.Dispose();
                    _wallpaperBitmap = new Bitmap(ms);
                    _loadedWallpaperPath = path;
                    return;
                }
            }
        }
        catch { }

        if (_wallpaperBitmap is null)
        {
            // Fallback: generate a soft luminous ocean gradient bitmap so wallpaper mode never looks blank
            using var surface = SKSurface.Create(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Opaque));
            var canvas = surface.Canvas;
            using var paint = new SKPaint
            {
                Shader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0),
                    new SKPoint(1280, 720),
                    new[] { SKColor.Parse("#0EA5E9"), SKColor.Parse("#1D4ED8"), SKColor.Parse("#0F172A") },
                    new[] { 0f, 0.55f, 1f },
                    SKShaderTileMode.Clamp)
            };
            canvas.DrawRect(0, 0, 1280, 720, paint);
            using var snap = surface.Snapshot();
            using var png = snap.Encode(SKEncodedImageFormat.Png, 90);
            using var ms = new MemoryStream(png.ToArray());
            _wallpaperBitmap = new Bitmap(ms);
        }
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
        _liveBitmap?.Dispose();
        _liveBitmap = null;
        _wallpaperBitmap?.Dispose();
        _wallpaperBitmap = null;
    }
}
