using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Platform;
using SkiaSharp;

namespace LiquidGlassAvaloniaUI.Rendering;

/// <summary>
/// Thread-safe per-shader lazy loader and compiler for embedded Liquid Glass SkSL shaders.
/// Compiles each shader strictly on first demand so apps using only single-surface glass
/// never pay multi-second startup/driver compilation for unused multi-shape/chrome/lens shaders.
/// </summary>
internal static class LiquidGlassShaderRegistry
{
    private const string ShaderBaseUri = "avares://LiquidGlassAvaloniaUI/Assets/Shaders/";

    private static readonly object s_lock = new();
    private static readonly List<string> s_errors = new();

    private static bool s_shadowLoaded;
    private static bool s_singleLoaded;
    private static bool s_groupLoaded;
    private static bool s_kawaseDownLoaded;
    private static bool s_kawaseUpLoaded;
    private static bool s_chromeLoaded;
    private static bool s_lensLoaded;
    private static bool s_contentWarpLoaded;

    private static SKRuntimeEffect? s_shadow;
    private static SKRuntimeEffect? s_single;
    private static SKRuntimeEffect? s_group;
    private static SKRuntimeEffect? s_kawaseDown;
    private static SKRuntimeEffect? s_kawaseUp;
    private static SKRuntimeEffect? s_chrome;
    private static SKRuntimeEffect? s_lens;
    private static SKRuntimeEffect? s_contentWarp;

    public static SKRuntimeEffect? Shadow => GetOrLoad(ref s_shadowLoaded, ref s_shadow, "LiquidGlassShadow.sksl");
    public static SKRuntimeEffect? Single => GetOrLoad(ref s_singleLoaded, ref s_single, "LiquidGlassSingle.sksl");
    public static SKRuntimeEffect? Group => GetOrLoad(ref s_groupLoaded, ref s_group, "LiquidGlassGroup.sksl");
    public static SKRuntimeEffect? KawaseDown => GetOrLoad(ref s_kawaseDownLoaded, ref s_kawaseDown, "KawaseDown.sksl");
    public static SKRuntimeEffect? KawaseUp => GetOrLoad(ref s_kawaseUpLoaded, ref s_kawaseUp, "KawaseUp.sksl");
    public static SKRuntimeEffect? Chrome => GetOrLoad(ref s_chromeLoaded, ref s_chrome, "LiquidGlassChrome.sksl");
    public static SKRuntimeEffect? Lens => GetOrLoad(ref s_lensLoaded, ref s_lens, "LiquidGlassLens.sksl");
    public static SKRuntimeEffect? ContentWarp => GetOrLoad(ref s_contentWarpLoaded, ref s_contentWarp, "LiquidGlassContentWarp.sksl");

    public static string? CompilationErrors
    {
        get
        {
            lock (s_lock)
                return s_errors.Count > 0 ? string.Join(" | ", s_errors) : null;
        }
    }

    public static void EnsureLoaded()
    {
        _ = Shadow;
        _ = Single;
        _ = Group;
        _ = KawaseDown;
        _ = KawaseUp;
        _ = Chrome;
        _ = Lens;
        _ = ContentWarp;
    }

    /// <summary>
    /// Pre-warms only the core single-surface refraction and Dual-Kawase blur shaders (3 tiny shaders).
    /// Safe to invoke from a background thread during app startup once AssetLoader is ready.
    /// </summary>
    public static void PrewarmCoreShaders()
    {
        _ = Single;
        _ = KawaseDown;
        _ = KawaseUp;
    }

    private static SKRuntimeEffect? GetOrLoad(ref bool loaded, ref SKRuntimeEffect? slot, string fileName)
    {
        if (System.Threading.Volatile.Read(ref loaded))
            return slot;

        lock (s_lock)
        {
            if (loaded)
                return slot;

            slot = Compile(fileName);
            System.Threading.Volatile.Write(ref loaded, true);
            return slot;
        }
    }

    private static SKRuntimeEffect? Compile(string fileName)
    {
        try
        {
            var uri = new Uri(ShaderBaseUri + fileName);
            using Stream stream = AssetLoader.Open(uri);
            using var reader = new StreamReader(stream);
            string code = reader.ReadToEnd();

            var effect = SKRuntimeEffect.CreateShader(code, out string? errorText);
            if (effect is null)
                s_errors.Add($"{fileName}: {errorText}");
            return effect;
        }
        catch (Exception ex)
        {
            s_errors.Add($"{fileName}: {ex.Message}");
            return null;
        }
    }
}
