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
            LoadWallpaperBackdrop();
            ActiveBackendName = "Wallpaper (Screenshot-Friendly)";
            Dispatcher.UIThread.Post(() => FrameUpdated?.Invoke(), DispatcherPriority.Render);
            return;
        }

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
            StopCaptureThread();
            LoadWallpaperBackdrop();
            ActiveBackendName = "Wallpaper (Screenshot-Friendly)";
            Dispatcher.UIThread.Post(() => FrameUpdated?.Invoke(), DispatcherPriority.Render);
        }
        else
        {
            Start(false);
        }
    }

    /// <summary>Returns the current GPU-ready backdrop bitmap and its virtual-screen pixel bounds.</summary>
    public bool TryGetBackdrop(out Bitmap? bitmap, out PixelRect virtualBounds, out bool isWallpaperStretch)
    {
        if (_allowScreenCapture)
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
    /// Runs in ~0.01 ms directly against the cached pixel buffer.
    /// </summary>
    public double SampleRegionLuminance(PixelRect screenRegion)
    {
        if (_allowScreenCapture) return 0.55;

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
        DxgiDesktopCapturer? dxgi = new DxgiDesktopCapturer();
        bool useDxgi = false;
        try
        {
            useDxgi = dxgi.Initialize();
        }
        catch
        {
            useDxgi = false;
        }

        ActiveBackendName = useDxgi ? "DXGI Desktop Duplication (GPU)" : "GDI WDA_EXCLUDEFROMCAPTURE";
        int dxgiRetryCooldown = 0;
        var sw = Stopwatch.StartNew();
        long lastNotifyMs = 0;

        try
        {
            while (!token.IsCancellationRequested && !_allowScreenCapture)
            {
                var curRect = Win32Interop.GetVirtualScreenRect();
                if (curRect.Width != _vWidth || curRect.Height != _vHeight || curRect.Left != _vLeft || curRect.Top != _vTop)
                {
                    RefreshVirtualBounds();
                    if (useDxgi)
                    {
                        dxgi.Dispose();
                        dxgi = new DxgiDesktopCapturer();
                        useDxgi = dxgi.Initialize();
                        ActiveBackendName = useDxgi ? "DXGI Desktop Duplication (GPU)" : "GDI WDA_EXCLUDEFROMCAPTURE";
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

                if (useDxgi)
                {
                    // Completely lock-free DXGI acquire + GPU staging copy + pixel-diff check!
                    updated = dxgi.TryCaptureUpdates(workBuf, left, top, w, h, 80, out bool accessLost);

                    if (accessLost)
                    {
                        dxgi.Dispose();
                        dxgi = new DxgiDesktopCapturer();
                        Thread.Sleep(250);
                        useDxgi = !token.IsCancellationRequested && dxgi.Initialize();
                        ActiveBackendName = useDxgi ? "DXGI Desktop Duplication (GPU)" : "GDI WDA_EXCLUDEFROMCAPTURE";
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
                    updated = Win32Interop.CaptureScreenRegionBgra(left, top, w, h, workBuf);
                    Thread.Sleep(60);

                    if (--dxgiRetryCooldown <= 0)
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
            dxgi.Dispose();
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

    private void LoadWallpaperBackdrop()
    {
        try
        {
            string? path = Win32Interop.GetCurrentWallpaperPath();
            if (!string.IsNullOrEmpty(path) && path != _loadedWallpaperPath && File.Exists(path))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var codec = SKCodec.Create(fs);
                if (codec is not null)
                {
                    var info = codec.Info;
                    int targetW = Math.Min(info.Width, 1920);
                    int targetH = Math.Max(1, (int)Math.Round(info.Height * (targetW / (double)info.Width)));
                    var scaledInfo = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Opaque);
                    using var bmp = new SKBitmap(scaledInfo);
                    codec.GetPixels(scaledInfo, bmp.GetPixels());
                    using var img = SKImage.FromBitmap(bmp);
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
