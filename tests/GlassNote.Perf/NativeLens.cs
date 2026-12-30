using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using GlassNote.Models;
using GlassNote.Services;
using LiquidGlassAvaloniaUI;
using LiquidGlassAvaloniaUI.Geometry;
using LiquidGlassAvaloniaUI.Rendering;
using SkiaSharp;

// Isolate the cost of a real Lens draw from Avalonia startup and live capture.
// A synthetic gradient keeps this control reproducible across desktop layouts.
internal sealed class NativeLens : IDisposable
{
    private readonly SKRuntimeEffect effect;
    private readonly LiquidGlassBlurEngine blur = new();
    internal long Frames => LiquidGlassDiagnostics.Snapshot.GlassDraws;

    internal NativeLens()
    {
        using var reader = new StreamReader(typeof(NativeLens).Assembly.GetManifestResourceStream("Lens.sksl")!);
        effect = SKRuntimeEffect.CreateShader(reader.ReadToEnd(), out var error)
            ?? throw new InvalidOperationException(error);
    }

    public void Dispose()
    {
        blur.Dispose();
        effect.Dispose();
    }
    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(nint bitmap);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint dc, int[] header, uint usage, out nint pixels, nint section, uint offset);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint hwnd, uint msg, nint wp, nint lp);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);

    internal nint Show(nint hwnd, DesktopBackdropService? capture, byte[]? rendered = null)
    {
        const int w = 510, h = 450;
        int[] header = [40, w, -h, 1 | (32 << 16), 0, 0, 0, 0, 0, 0];
        nint bitmap = CreateDIBSection(0, header, 0, out var pixels, 0, 0);
        if (bitmap == 0) throw new System.ComponentModel.Win32Exception();
        try
        {
            if (rendered != null)
                Marshal.Copy(rendered, 0, pixels, checked(w * h * 4));
            else using (var target = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), pixels, w * 4))
            {
                Render(target, hwnd, capture);
                target.Canvas.Flush();
            }
            const uint setImage = 0x172, getImage = 0x173;
            SendMessageW(hwnd, setImage, 0, bitmap);
            var installed = SendMessageW(hwnd, getImage, 0, 0);
            if (installed == 0) throw new InvalidOperationException("Missing native bitmap");
            // The STATIC control can copy an alpha bitmap on STM_SETIMAGE.
            if (installed != bitmap) DeleteObject(bitmap);
            bitmap = installed;
            ShowWindow(hwnd, 4);
            return bitmap;
        }
        catch
        {
            DeleteObject(bitmap);
            throw;
        }
    }

    internal void Render(SKSurface surface, nint hwnd, DesktopBackdropService? capture)
    {
        var canvas = surface.Canvas;
        using var restore = new SKAutoCanvasRestore(canvas, true);
        canvas.Scale(1.5f);
        using var gradient = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(340, 300),
            new[] { SKColors.LightSkyBlue, SKColors.White, SKColors.Plum }, SKShaderTileMode.Clamp);
        using var background = new SKPaint { Shader = gradient };
        if (capture == null) canvas.DrawPaint(background);
        else if (!capture.DrawRegionToCanvas(hwnd, canvas, null, new PixelPoint(100, 120),
                     510, 450, SKRect.Create(340, 300)))
            throw new InvalidOperationException("No live background available");
        var recipe = GlassStyleMetadata.GetRecipe(GlassStyleKind.Lens);
        var parameters = LiquidGlassRenderParams.Lens with
        {
            BlurRadius = (float)recipe.BlurRadius, BlurEdge = recipe.BlurEdge,
            RefractionThickness = (float)recipe.RefractionThickness,
            RefractionDistance = (float)recipe.RefractionDistance,
            IndexOfRefraction = (float)recipe.IndexOfRefraction, Dispersion = (float)recipe.Dispersion,
            Tint = recipe.Tint, GlareIntensity = (float)recipe.GlareIntensity,
            FresnelIntensity = (float)recipe.FresnelIntensity
        };
        var shape = LiquidGlassShapeDescriptor.Create(170, 150, 324, 284, 32, 0.6);
        using var draw = new LiquidGlassDrawOperation(new Rect(0, 0, 340, 300), [shape], 1, 0, 0,
            ContinuousCornerMath.BuildRectangleContour(324, 284, 32, 0.6), parameters, blur);
        long before = Frames;
        draw.DrawSurface(surface, canvas, null, effect, true, Stopwatch.GetTimestamp());
        if (Frames == before)
            throw new InvalidOperationException("Lens draw failed");
        using var font = new SKFont(SKTypeface.Default, 18);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.DrawText("GlassNote test", 24, 52, SKTextAlign.Left, font, ink);
    }
}
