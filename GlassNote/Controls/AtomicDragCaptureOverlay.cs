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
/// Zero-overhead final overlay placed as the last child of a NoteWindow root Grid.
/// - In <see cref="CaptureMode.Off"/> (idle/normal): exits immediately with zero allocations.
/// - In <see cref="CaptureMode.AtomicDrag"/>: atomically snapshots the finished GPU frame to
///   <see cref="AtomicDragProxy"/> via <c>UpdateLayeredWindow</c>, then clears the stationary
///   swapchain so only the atomic proxy window is visible on screen (0.000px misalignment!).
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

    private readonly object _stateLock = new();
    private CaptureMode _mode = CaptureMode.Off;
    private AtomicDragProxy? _proxy;
    private PixelPoint _targetPos;
    private Action? _onFrameCommitted;
    private Action? _onHandoffRendered;

    public AtomicDragCaptureOverlay()
    {
        IsHitTestVisible = false;
    }

    internal void SetAtomicDrag(AtomicDragProxy proxy, PixelPoint targetPos, Action? onFrameCommitted)
    {
        lock (_stateLock)
        {
            _mode = CaptureMode.AtomicDrag;
            _proxy = proxy;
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
            _onFrameCommitted = null;
            _onHandoffRendered = null;
        }
    }

    public override void Render(DrawingContext context)
    {
        CaptureMode mode;
        AtomicDragProxy? proxy;
        PixelPoint targetPos;
        Action? onCommitted;
        Action? onHandoff;

        lock (_stateLock)
        {
            mode = _mode;
            if (mode == CaptureMode.Off)
                return;

            proxy = _proxy;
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

        if (mode == CaptureMode.AtomicDrag && proxy is not null)
        {
            context.Custom(new AtomicCaptureDrawOp(bounds, proxy, targetPos, onCommitted));
        }
        else if (mode == CaptureMode.HandoffOnce)
        {
            context.Custom(new HandoffNotifyDrawOp(bounds, onHandoff));
        }
    }

    private sealed class AtomicCaptureDrawOp : ICustomDrawOperation
    {
        private readonly Rect _bounds;
        private readonly AtomicDragProxy _proxy;
        private readonly PixelPoint _targetPos;
        private readonly Action? _onCommitted;

        public AtomicCaptureDrawOp(Rect bounds, AtomicDragProxy proxy, PixelPoint targetPos, Action? onCommitted)
        {
            _bounds = bounds;
            _proxy = proxy;
            _targetPos = targetPos;
            _onCommitted = onCommitted;
        }

        public Rect Bounds => _bounds;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => false;

        public void Render(ImmediateDrawingContext context)
        {
            try
            {
                var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (leaseFeature is null) return;

                using var lease = leaseFeature.Lease();
                var surface = lease.SkSurface;
                var canvas = lease.SkCanvas;
                if (surface is null) return;

                if (_proxy.CommitAtomicFrame(surface, _targetPos, out int w, out int h))
                {
                    canvas.Save();
                    canvas.ResetMatrix();
                    using var clearPaint = new SKPaint { BlendMode = SKBlendMode.Clear };
                    canvas.DrawRect(SKRect.Create(0, 0, w, h), clearPaint);
                    canvas.Restore();
                }
            }
            finally
            {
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
