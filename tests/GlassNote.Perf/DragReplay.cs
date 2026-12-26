using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Avalonia;
using GlassNote.Services;
using GlassNote.Views;

// Drive the real proxy and handoff without capturing or moving the user's mouse.
internal sealed class DragReplay(NoteWindow note)
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    private static FieldInfo Field(string name) => typeof(NoteWindow).GetField(name, Flags)
        ?? throw new MissingFieldException(name);
    private readonly Action<PixelPoint> draw = typeof(NoteWindow).GetMethod("RenderDragFrame", Flags)!
        .CreateDelegate<Action<PixelPoint>>(note);
    private readonly Stopwatch clock = new();
    private int issued;
    private bool finished;

    [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields | DynamicallyAccessedMemberTypes.NonPublicMethods, typeof(NoteWindow))]
    public bool Finished()
    {
        if (!clock.IsRunning)
        {
            Field("_isDragging").SetValue(note, true);
            DesktopBackdropService.Shared.SetInteractiveDrag(note.TryGetPlatformHandle()!.Handle, true);
            clock.Start();
            note.RequestAnimationFrame(Frame);
        }
        return finished;
    }

    private void Frame(TimeSpan _)
    {
        double t = clock.Elapsed.TotalSeconds;
        if (t > 10) throw new TimeoutException("Drag failed to commit");
        if ((int)Field("_dragRenderInFlight").GetValue(note)! == 0)
        {
            if (t >= 4)
            {
                if (issued < 20 || Field("_dragProxy").GetValue(note) == null)
                    throw new InvalidOperationException("Insufficient drag frames");
                typeof(NoteWindow).GetMethod("EndDirectDrag", Flags)!.Invoke(note, [null]);
                Console.WriteLine($"drag frames={issued} seconds={t:F2}");
                finished = true;
                return;
            }
            draw(new PixelPoint(400 + (int)(210 * Math.Sin(t * 2)), 240 + (int)(90 * Math.Cos(t * 3))));
            issued++;
        }
        note.RequestAnimationFrame(Frame);
    }

    public void VerifyRelease()
    {
        if (Field("_dragProxy").GetValue(note) != null || (bool)Field("_atomicDragActive").GetValue(note)!)
            throw new InvalidOperationException("Proxy retained after handoff");
    }
}
