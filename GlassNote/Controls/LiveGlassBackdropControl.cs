using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using LiquidGlassAvaloniaUI.Geometry;
using GlassNote.Services;
using SkiaSharp;

namespace GlassNote.Controls;

/// <summary>
/// Renders the exact 1:1 physical-pixel desktop/app region directly behind a LiquidGlassSurface,
/// clipped to the EXACT Apple G² continuous-corner contour of LiquidGlassAvaloniaUI.
/// Uses a direct Skia GPU draw operation backed by DesktopBackdropService's persistent VRAM texture
/// (0.00ms upload during drag, zero WriteableBitmap zombie texture bloat!).
/// </summary>
public sealed class LiveGlassBackdropControl : Control
{
    public static readonly StyledProperty<double> CornerRadiusValueProperty =
        AvaloniaProperty.Register<LiveGlassBackdropControl, double>(nameof(CornerRadiusValue), 28.0);

    public static readonly StyledProperty<double> CornerSmoothingProperty =
        AvaloniaProperty.Register<LiveGlassBackdropControl, double>(nameof(CornerSmoothing), 1.0);

    private (double W, double H, double R, double S) _clipKey;
    private Avalonia.Media.Geometry? _cachedClip;
    private long _lastRenderedDragSeq;
    private int _lastRenderedOriginX;
    private int _lastRenderedOriginY;

    static LiveGlassBackdropControl()
    {
        AffectsRender<LiveGlassBackdropControl>(CornerRadiusValueProperty, CornerSmoothingProperty);
    }

    public double CornerRadiusValue
    {
        get => GetValue(CornerRadiusValueProperty);
        set => SetValue(CornerRadiusValueProperty, value);
    }

    public double CornerSmoothing
    {
        get => GetValue(CornerSmoothingProperty);
        set => SetValue(CornerSmoothingProperty, value);
    }

    /// <summary>
    /// Optional exact physical screen origin injected during VSync-locked dragging/resizing.
    /// Eliminates Win32 PointToScreen() round-trip lag so refracted glass stays 1:1 locked to the cursor!
    /// </summary>
    public PixelPoint? OverrideScreenOrigin { get; set; }

    /// <summary>
    /// Monotonic drag frame sequence paired with <see cref="OverrideScreenOrigin"/> so
    /// <see cref="AtomicDragCaptureOverlay"/> only commits frames whose backdrop origin matches exactly.
    /// </summary>
    internal long OverrideFrameSeq { get; set; }
    internal System.IntPtr NoteHandle { get; set; }

    internal long LastRenderedDragSeq => System.Threading.Volatile.Read(ref _lastRenderedDragSeq);

    internal PixelPoint LastRenderedDragOrigin => new(
        System.Threading.Volatile.Read(ref _lastRenderedOriginX),
        System.Threading.Volatile.Read(ref _lastRenderedOriginY));

    internal void RecordRenderedDragFrame(long seq, PixelPoint origin)
    {
        System.Threading.Volatile.Write(ref _lastRenderedOriginX, origin.X);
        System.Threading.Volatile.Write(ref _lastRenderedOriginY, origin.Y);
        System.Threading.Volatile.Write(ref _lastRenderedDragSeq, seq);
    }

    public LiveGlassBackdropControl()
    {
        IsHitTestVisible = false;
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 1 || h <= 1) return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        double scale = topLevel.RenderScaling;
        if (scale <= 0) scale = 1.0;

        PixelPoint screenTopLeft;
        if (OverrideScreenOrigin is { } ov)
        {
            screenTopLeft = ov;
        }
        else
        {
            try
            {
                screenTopLeft = this.PointToScreen(new Point(0, 0));
            }
            catch
            {
                return;
            }
        }

        double physW = w * scale;
        double physH = h * scale;

        var clip = GetOrBuildClip(w, h, CornerRadiusValue, CornerSmoothing);
        using (context.PushGeometryClip(clip))
        {
            context.Custom(new DirectBackdropDrawOperation(
                new Rect(0, 0, w, h),
                screenTopLeft,
                physW,
                physH,
                this,
                OverrideFrameSeq));
        }
    }

    private Avalonia.Media.Geometry GetOrBuildClip(double w, double h, double r, double s)
    {
        var key = (Math.Round(w, 2), Math.Round(h, 2), Math.Round(r, 2), Math.Round(s, 3));
        if (_cachedClip is null || _clipKey != key)
        {
            _clipKey = key;
            _cachedClip = ContinuousCornerMath.BuildClipGeometry(w, h, r, s);
        }
        return _cachedClip;
    }

    private sealed class DirectBackdropDrawOperation : ICustomDrawOperation
    {
        private readonly Rect _bounds;
        private readonly PixelPoint _screenTopLeft;
        private readonly double _physW;
        private readonly double _physH;
        private readonly LiveGlassBackdropControl _owner;
        private readonly long _frameSeq;
        private readonly System.IntPtr _hwnd;

        public DirectBackdropDrawOperation(
            Rect bounds,
            PixelPoint screenTopLeft,
            double physW,
            double physH,
            LiveGlassBackdropControl owner,
            long frameSeq)
        {
            _bounds = bounds;
            _screenTopLeft = screenTopLeft;
            _physW = physW;
            _physH = physH;
            _owner = owner;
            _hwnd = owner.NoteHandle;
            _frameSeq = frameSeq;
        }

        public Rect Bounds => _bounds;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => false;

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null) return;

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            var grContext = lease.GrContext;

            if (DesktopBackdropService.Shared.DrawRegionToCanvas(
                    _hwnd,
                    canvas,
                    grContext,
                    _screenTopLeft,
                    _physW,
                    _physH,
                    SKRect.Create((float)_bounds.X, (float)_bounds.Y, (float)_bounds.Width, (float)_bounds.Height)))
            {
                NoteLayers.Shared.Draw(_hwnd, canvas, _screenTopLeft, _physW, _physH,
                    SKRect.Create((float)_bounds.X, (float)_bounds.Y, (float)_bounds.Width, (float)_bounds.Height));
                if (_frameSeq > 0) _owner.RecordRenderedDragFrame(_frameSeq, _screenTopLeft);
            }
        }
    }
}
