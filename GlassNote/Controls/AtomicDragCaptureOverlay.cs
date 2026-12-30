using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using GlassNote.Services;
using SkiaSharp;

namespace GlassNote.Controls;

/// <summary>
/// Final overlay placed as the last child of a NoteWindow root Grid.
/// - In normal mode, publish the finished surface when another note can sample it.
/// - In <see cref="CaptureMode.AtomicDrag"/>: enforces 4 strict anti-flicker guards before committing
///   to <see cref="AtomicDragProxy"/> via DirectComposition:
///     1. One-shot commit token (retained SceneGraph can never replay the same draw op twice).
///     2. Full-frame clip check (blinking caret / hover partial dirty-rects NEVER snapshot!).
///     3. Lockstep <c>(frameSeq, origin)</c> verification against <see cref="LiveGlassBackdropControl"/>.
///     4. Unconditional <c>canvas.Clear(Transparent)</c> inside the active clip so no ghost caret or
///        button ever flashes on the stationary NoteWindow!
/// - In <see cref="CaptureMode.HandoffOnce"/>: lets the final normal frame render visibly and
///   fires <see cref="OnHandoffRendered"/> so the proxy hides seamlessly after DWM latches.
/// </summary>
public sealed class AtomicDragCaptureOverlay : Control
{
    public enum CaptureMode
    {
        Off = 0,
        AtomicDrag = 1,
        HandoffOnce = 2
    }

    internal IntPtr NoteHandle { get; set; }
    private readonly object _stateLock = new();
    private Action<SKImage>? _snapshot;

    internal void RequestStillFrame(Action<SKImage> onFrame)
    {
        Interlocked.Exchange(ref _snapshot, onFrame);
        InvalidateVisual();
    }

    private CaptureMode _mode = CaptureMode.Off;
    private AtomicDragProxy? _proxy;
    private LiveGlassBackdropControl? _activeBackdrop;
    private long _frameSeq;
    private PixelPoint _expectedOrigin;
    private PixelPoint _targetPos;
    private Action? _onFrameCommitted;
    private Action? _onHandoffRendered;

    public AtomicDragCaptureOverlay()
    {
        IsHitTestVisible = false;
    }

    internal void SetAtomicDrag(
        AtomicDragProxy proxy,
        LiveGlassBackdropControl activeBackdrop,
        long frameSeq,
        PixelPoint expectedOrigin,
        PixelPoint targetPos,
        Action? onFrameCommitted)
    {
        lock (_stateLock)
        {
            _mode = CaptureMode.AtomicDrag;
            _proxy = proxy;
            _activeBackdrop = activeBackdrop;
            _frameSeq = frameSeq;
            _expectedOrigin = expectedOrigin;
            _targetPos = targetPos;
            _onFrameCommitted = onFrameCommitted;
            _onHandoffRendered = null;
        }
    }

    internal void SetHandoffOnce(Action? onHandoffRendered)
    {
        lock (_stateLock)
        {
            _mode = CaptureMode.HandoffOnce;
            _proxy = null;
            _activeBackdrop = null;
            _frameSeq = 0;
            _onFrameCommitted = null;
            _onHandoffRendered = onHandoffRendered;
        }
    }

    internal void SetOff()
    {
        lock (_stateLock)
        {
            _mode = CaptureMode.Off;
            _proxy = null;
            _activeBackdrop = null;
            _frameSeq = 0;
            _onFrameCommitted = null;
            _onHandoffRendered = null;
        }
    }

    public override void Render(DrawingContext context)
    {
        CaptureMode mode;
        AtomicDragProxy? proxy;
        LiveGlassBackdropControl? backdrop;
        long frameSeq;
        PixelPoint expectedOrigin;
        PixelPoint targetPos;
        Action? onCommitted;
        Action? onHandoff;

        lock (_stateLock)
        {
            mode = _mode;

            proxy = _proxy;
            backdrop = _activeBackdrop;
            frameSeq = _frameSeq;
            expectedOrigin = _expectedOrigin;
            targetPos = _targetPos;
            onCommitted = _onFrameCommitted;
            onHandoff = _onHandoffRendered;

            if (mode == CaptureMode.HandoffOnce)
            {
                _mode = CaptureMode.Off;
                _onHandoffRendered = null;
            }
        }

        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        if (mode == CaptureMode.AtomicDrag && proxy is not null && backdrop is not null)
        {
            context.Custom(new AtomicCaptureDrawOp(
                bounds, proxy, backdrop, frameSeq, expectedOrigin, targetPos, onCommitted));
        }
        else
        {
            if (NoteHandle != IntPtr.Zero)
                context.Custom(new PublishDrawOp(bounds, NoteHandle, this));
            if (mode == CaptureMode.HandoffOnce)
                context.Custom(new HandoffNotifyDrawOp(bounds, onHandoff));
        }
    }

    private sealed class PublishDrawOp(Rect bounds, IntPtr handle, AtomicDragCaptureOverlay owner) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => false;
        public void Render(ImmediateDrawingContext context)
        {
            bool publish = NoteLayers.Shared.NeedsFrame(handle);
            if (!publish && Volatile.Read(ref owner._snapshot) == null) return;
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature is null) return;
            using var lease = feature.Lease();
            if (lease.SkSurface is not { } surface) return;
            if (publish) NoteLayers.Shared.Publish(handle, surface);
            if (Volatile.Read(ref owner._snapshot) == null) return;
            using var image = surface.Snapshot();
            if (image != null && lease.SkCanvas.DeviceClipBounds.Contains(SKRectI.Create(image.Width, image.Height)))
                Interlocked.Exchange(ref owner._snapshot, null)?.Invoke(image);
        }
    }

    private sealed class AtomicCaptureDrawOp : ICustomDrawOperation
    {
        private readonly Rect _bounds;
        private readonly AtomicDragProxy _proxy;
        private readonly LiveGlassBackdropControl _backdrop;
        private readonly long _frameSeq;
        private readonly PixelPoint _expectedOrigin;
        private readonly PixelPoint _targetPos;
        private readonly Action? _onCommitted;
        private int _committed;

        public AtomicCaptureDrawOp(
            Rect bounds,
            AtomicDragProxy proxy,
            LiveGlassBackdropControl backdrop,
            long frameSeq,
            PixelPoint expectedOrigin,
            PixelPoint targetPos,
            Action? onCommitted)
        {
            _bounds = bounds;
            _proxy = proxy;
            _backdrop = backdrop;
            _frameSeq = frameSeq;
            _expectedOrigin = expectedOrigin;
            _targetPos = targetPos;
            _onCommitted = onCommitted;
        }

        public Rect Bounds => _bounds;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => false;

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null)
            {
                _onCommitted?.Invoke();
                return;
            }

            using var lease = leaseFeature.Lease();
            var surface = lease.SkSurface;
            var canvas = lease.SkCanvas;
            if (surface is null)
            {
                _onCommitted?.Invoke();
                return;
            }

            bool didCommit = false;
            try
            {
                var mappedFull = canvas.TotalMatrix.MapRect(
                    SKRect.Create(0, 0, (float)_bounds.Width, (float)_bounds.Height));
                var clip = canvas.DeviceClipBounds;

                bool isFullFrame = clip.Width >= mappedFull.Width - 2.5f
                                && clip.Height >= mappedFull.Height - 2.5f;
                bool seqMatches = _backdrop.LastRenderedDragSeq == _frameSeq
                               && _backdrop.LastRenderedDragOrigin == _expectedOrigin;

                if (isFullFrame && seqMatches && Interlocked.Exchange(ref _committed, 1) == 0)
                {
                    if (_proxy.CommitAtomicFrame(surface, _targetPos))
                        NoteLayers.Shared.Publish(_backdrop.NoteHandle, surface, _targetPos);
                    didCommit = true;
                }
            }
            finally
            {
                // Unconditionally clear stationary NoteWindow inside current clip (full frame OR partial
                // caret-blink / hover dirty rect) so zero ghost carets/buttons ever flash at startPos!
                canvas.Clear(SKColors.Transparent);
                if (didCommit)
                    _onCommitted?.Invoke();
            }
        }
    }

    private sealed class HandoffNotifyDrawOp : ICustomDrawOperation
    {
        private readonly Rect _bounds;
        private readonly Action? _onHandoff;
        private int _fired;

        public HandoffNotifyDrawOp(Rect bounds, Action? onHandoff)
        {
            _bounds = bounds;
            _onHandoff = onHandoff;
        }

        public Rect Bounds => _bounds;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (Interlocked.Exchange(ref _fired, 1) == 0)
                _onHandoff?.Invoke();
        }
    }
}
