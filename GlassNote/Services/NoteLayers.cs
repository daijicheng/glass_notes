using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Threading;
using SkiaSharp;

namespace GlassNote.Services;

// The desktop capture excludes all note HWNDs. Insert finished notes back into
// the backdrop before the receiving note runs its own blur/refraction pass.
internal sealed class NoteLayers : IDisposable
{
    internal static readonly NoteLayers Shared = new();
    internal readonly record struct Layer(IntPtr Handle, PixelRect Bounds, bool IsNote);

    private readonly object _gate = new();
    private Layer[] _stack = Array.Empty<Layer>(); // front to back
    private readonly Dictionary<IntPtr, (SKImage Image, PixelRect Area)> _frames = new();
    private readonly Dictionary<IntPtr, PixelRect> _viewports = new();
    private readonly HashSet<IntPtr> _pending = new();
    private bool _posted;
    private bool _disposed;
    private IntPtr _dragOwner;
    internal event Action<IntPtr>? Redraw;

    private int Index(IntPtr handle)
    {
        for (int i = 0; i < _stack.Length; i++)
            if (_stack[i].IsNote && _stack[i].Handle == handle) return i;
        return -1;
    }

    private bool HasConsumer(int index)
    {
        if (index <= 0) return false;
        var source = _stack[index];
        for (int i = 0; i < index; i++)
        {
            var upper = _stack[i];
            if (!upper.IsNote) continue;
            if (source.Handle == _dragOwner || upper.Handle == _dragOwner ||
                source.Bounds.Intersects(upper.Bounds)) return true;
        }
        return false;
    }

    internal void SetDragOwner(IntPtr handle)
    {
        lock (_gate)
        {
            if (_disposed || handle == _dragOwner) return;
            _dragOwner = handle;
            for (int i = 1; i < _stack.Length; i++)
            {
                var layer = _stack[i];
                if (!layer.IsNote) continue;
                // Preload lower windows at pointer-down, before the proxy crosses them.
                if (HasConsumer(i))
                {
                    if (!_frames.TryGetValue(layer.Handle, out var cached) ||
                        (handle != IntPtr.Zero && cached.Area != layer.Bounds))
                        Queue(layer.Handle);
                }
                else if (_frames.Remove(layer.Handle, out var old)) old.Image.Dispose();
            }
        }
    }

    internal bool NeedsFrame(IntPtr handle)
    {
        lock (_gate) return HasConsumer(Index(handle));
    }

    // A single EnumWindows snapshot gives every consumer the same acyclic order.
    internal void Update(Layer[] stack)
    {
        lock (_gate)
        {
            if (_disposed || _stack.AsSpan().SequenceEqual(stack)) return;
            var old = _stack;
            _stack = stack;
            _viewports.Clear();
            foreach (var layer in old)
            {
                if (!layer.IsNote) continue;
                int i = Index(layer.Handle);
                // Discard images baked with the previous lower-note order. Otherwise
                // switching A/B could feed a picture of A back into A for a frame.
                if (!HasConsumer(i) || layer.Bounds != stack[i].Bounds ||
                    !old.SkipWhile(x => x.Handle != layer.Handle).Where(x => x.IsNote)
                        .SequenceEqual(stack.Skip(i).Where(x => x.IsNote)))
                {
                    if (_frames.Remove(layer.Handle, out var frame)) frame.Image.Dispose();
                }
                if (i < 0) Queue(layer.Handle);
            }
            foreach (var layer in stack)
                if (layer.IsNote) Queue(layer.Handle);
        }
    }

    private void Queue(IntPtr handle)
    {
        _pending.Add(handle);
        if (_posted) return;
        _posted = true;
        Dispatcher.UIThread.Post(Flush, DispatcherPriority.Render);
    }

    private void Flush()
    {
        IntPtr[] handles;
        lock (_gate)
        {
            handles = _pending.ToArray();
            _pending.Clear();
            _posted = false;
        }
        foreach (var handle in handles) Redraw?.Invoke(handle);
    }

    // The upper glass samples a clipped backdrop, so only the intersections
    // can contribute. Keep the entire source during movement, before crossing.
    private static PixelRect ReadArea(Layer[] stack, int index, PixelRect source, IntPtr drag)
    {
        if (drag != IntPtr.Zero) return source;
        int l = source.Right, t = source.Bottom, r = source.X, b = source.Y;
        for (int i = 0; i < index; i++)
        {
            var upper = stack[i];
            if (!upper.IsNote || !upper.Bounds.Intersects(source)) continue;
            l = Math.Min(l, upper.Bounds.X);
            t = Math.Min(t, upper.Bounds.Y);
            r = Math.Max(r, upper.Bounds.Right);
            b = Math.Max(b, upper.Bounds.Bottom);
        }
        if (r <= l || b <= t) return default;
        return source.Intersect(new PixelRect(l - 1, t - 1, r - l + 2, b - t + 2));
    }

    // Snapshot the final surface before the drag overlay clears the stationary
    // window. Raster images are safe across separate Skia GPU contexts.
    internal void Publish(IntPtr handle, SKSurface surface, PixelPoint? position = null)
    {
        Layer[] stack;
        int index;
        IntPtr drag;
        lock (_gate)
        {
            index = Index(handle);
            if (!HasConsumer(index)) return;
            stack = _stack;
            drag = _dragOwner;
        }

        var origin = position ?? stack[index].Bounds.Position;
        using var snapshot = surface.Snapshot();
        if (snapshot is null) return;
        var source = new PixelRect(origin.X, origin.Y, snapshot.Width, snapshot.Height);
        var area = position.HasValue ? source : ReadArea(stack, index, source, drag);
        if (area.Width <= 0 || area.Height <= 0) return;
        using var pixels = new SKBitmap(area.Width, area.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (!snapshot.ReadPixels(pixels.Info, pixels.GetPixels(), pixels.RowBytes,
                area.X - origin.X, area.Y - origin.Y)) return;
        pixels.SetImmutable();
        var image = SKImage.FromBitmap(pixels);
        if (image is null) return;
        lock (_gate)
        {
            if (_stack != stack || _disposed || !HasConsumer(index) ||
                (drag != _dragOwner && _dragOwner != IntPtr.Zero))
            {
                image.Dispose();
                return;
            }
            if (_frames.TryGetValue(handle, out var cached) && cached.Area == area)
            {
                using var previousPixels = cached.Image.PeekPixels();
                if (previousPixels != null && pixels.GetPixelSpan().SequenceEqual(previousPixels.GetPixelSpan()))
                {
                    image.Dispose();
                    return;
                }
            }
            _frames.Remove(handle, out var previous);
            _frames[handle] = (image, area);
            previous.Image?.Dispose();
            for (int i = 0; i < index; ++i)
            {
                var upper = stack[i];
                if (!upper.IsNote) continue;
                var view = _viewports.GetValueOrDefault(upper.Handle, upper.Bounds);
                if (view.Intersects(area) || view.Intersects(previous.Area))
                    Queue(upper.Handle);
            }
        }
    }

    internal void Draw(IntPtr handle, SKCanvas canvas, PixelPoint origin, double width, double height, SKRect dst)
    {
        lock (_gate)
        {
            if (_stack.Length < 2) return;
            int top = Index(handle);
            if (top < 0 || top == _stack.Length - 1 || width <= 0 || height <= 0) return;
            var viewport = new PixelRect(origin.X, origin.Y, (int)Math.Ceiling(width), (int)Math.Ceiling(height));
            // During a proxy drag the real HWND stays put while its sampling region moves.
            _viewports[handle] = viewport;
            using var restore = new SKAutoCanvasRestore(canvas, true);
            canvas.ClipRect(dst);
            canvas.Translate(dst.Left, dst.Top);
            canvas.Scale(dst.Width / (float)width, dst.Height / (float)height);
            for (int i = _stack.Length - 1; i > top; --i)
            {
                var lower = _stack[i];
                if (!lower.IsNote || !_frames.TryGetValue(lower.Handle, out var frame) ||
                    !viewport.Intersects(frame.Area)) continue;

                using var clip = new SKAutoCanvasRestore(canvas, true);
                // The base already contains external windows. Leave their pixels
                // visible wherever they sit between the two notes in Z order.
                for (int j = top + 1; j < i; ++j)
                {
                    var blocker = _stack[j];
                    if (blocker.IsNote || !blocker.Bounds.Intersects(frame.Area)) continue;
                    var r = blocker.Bounds;
                    canvas.ClipRect(SKRect.Create(r.X - origin.X, r.Y - origin.Y, r.Width, r.Height),
                        SKClipOperation.Difference);
                }
                canvas.DrawImage(frame.Image, frame.Area.X - origin.X, frame.Area.Y - origin.Y);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var f in _frames.Values) f.Image.Dispose();
            _frames.Clear();
            _viewports.Clear();
            _stack = Array.Empty<Layer>();
            _pending.Clear();
        }
    }
}
