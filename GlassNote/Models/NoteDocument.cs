using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Avalonia.Media;
using LiquidGlassAvaloniaUI;

namespace GlassNote.Models;

public enum GlassStyleKind
{
    Clear,
    Regular,
    Amber,
    Frosted,
    Dark,
    Lens
}

public enum NoteBlockKind
{
    Heading,
    Paragraph,
    Todo,
    Bullet,
    Code,
    Image
}

public sealed class NoteBlock
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public NoteBlockKind Kind { get; set; } = NoteBlockKind.Paragraph;
    public string Text { get; set; } = string.Empty;
    public bool IsChecked { get; set; }
    public bool IsBold { get; set; }
    public bool IsItalic { get; set; }
    public bool IsUnderline { get; set; }
    public bool IsStrikethrough { get; set; }
    public string? ImageFileName { get; set; }
}

public sealed class NoteDocument
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public GlassStyleKind Style { get; set; } = GlassStyleKind.Dark;
    public bool IsPinned { get; set; }
    public bool IsCollapsed { get; set; }
    public bool IsOpen { get; set; } = true;
    public bool IsDeleted { get; set; }

    public int X { get; set; } = int.MinValue;
    public int Y { get; set; } = int.MinValue;
    // Golden-ratio portrait default (550 / 340 = 1.6176 ≈ φ)
    public double Width { get; set; } = 340;
    public double Height { get; set; } = 550;

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public List<NoteBlock> Blocks { get; set; } = new();

    [JsonIgnore]
    public string DisplayTitle
    {
        get
        {
            var firstText = Blocks.FirstOrDefault(b => b.Kind != NoteBlockKind.Image && !string.IsNullOrWhiteSpace(b.Text));
            if (firstText is null)
            {
                return Blocks.Any(b => b.Kind == NoteBlockKind.Image) ? "图片便签" : "新建便签";
            }
            string s = firstText.Text.Trim();
            int nl = s.IndexOfAny(['\r', '\n']);
            if (nl >= 0) s = s[..nl].Trim();
            return s.Length > 48 ? s[..48] + "…" : s;
        }
    }

    [JsonIgnore]
    public string DisplaySnippet
    {
        get
        {
            var texts = Blocks
                .Where(b => b.Kind != NoteBlockKind.Image && !string.IsNullOrWhiteSpace(b.Text))
                .Skip(1)
                .Select(b => b.Text.Trim())
                .Take(2);
            string joined = string.Join(" · ", texts);
            if (string.IsNullOrEmpty(joined))
            {
                int imgCount = Blocks.Count(b => b.Kind == NoteBlockKind.Image);
                if (imgCount > 0) return $"包含 {imgCount} 张图片";
                return "点击继续编辑…";
            }
            return joined.Length > 72 ? joined[..72] + "…" : joined;
        }
    }

    [JsonIgnore]
    public int PendingTodoCount => Blocks.Count(b => b.Kind == NoteBlockKind.Todo && !b.IsChecked);

    [JsonIgnore]
    public string RelativeTimeLabel
    {
        get
        {
            var diff = DateTime.Now - UpdatedAt;
            if (diff.TotalMinutes < 2) return "刚刚";
            if (diff.TotalHours < 1) return $"{(int)diff.TotalMinutes} 分钟前";
            if (UpdatedAt.Date == DateTime.Today) return UpdatedAt.ToString("HH:mm");
            if (UpdatedAt.Date == DateTime.Today.AddDays(-1)) return "昨天";
            return UpdatedAt.ToString("MM/dd");
        }
    }
}

public sealed class AppSettings
{
    public GlassStyleKind DefaultStyle { get; set; } = GlassStyleKind.Dark;
    public bool AutoStart { get; set; } = false;
    public bool AdaptiveTextContrast { get; set; } = true;
}

public sealed class NotesDatabase
{
    public int Version { get; set; } = 1;
    public AppSettings Settings { get; set; } = new();
    public List<NoteDocument> Notes { get; set; } = new();
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(NotesDatabase))]
internal partial class GlassNoteJsonContext : JsonSerializerContext
{
}

public readonly record struct GlassNoteRecipe(
    LiquidGlassPreset BasePreset,
    double BlurRadius,
    double RefractionThickness,
    double RefractionDistance,
    double Dispersion,
    Color Tint,
    double GlareIntensity,
    double FresnelIntensity,
    bool PreferLightText,
    bool BlurEdge = true,
    double IndexOfRefraction = 1.42);

public static class GlassStyleMetadata
{
    /// <summary>
    /// Apple-grade optical recipes specifically calibrated for large readable sticky notes:
    /// creamy high-radius blur + refined low-distortion rim highlight (zero ugly 20px edge striping).
    /// </summary>
    public static GlassNoteRecipe GetRecipe(GlassStyleKind kind) => kind switch
    {
        // Rich smoked dark Liquid Glass (matches the beloved bottom editing capsule volume!)
        GlassStyleKind.Dark => new(
            BasePreset: LiquidGlassPreset.Dark,
            BlurRadius: 26.0,
            RefractionThickness: 12.0,
            RefractionDistance: 0.022,
            Dispersion: 2.0,
            Tint: Color.FromArgb(164, 14, 18, 26),
            GlareIntensity: 0.72,
            FresnelIntensity: 0.22,
            PreferLightText: true),

        // Silky frosted milk-white Apple glass card: legible even over high-detail mountain wallpapers
        GlassStyleKind.Frosted => new(
            BasePreset: LiquidGlassPreset.Frosted,
            BlurRadius: 30.0,
            RefractionThickness: 11.5,
            RefractionDistance: 0.020,
            Dispersion: 1.8,
            Tint: Color.FromArgb(132, 245, 248, 255),
            GlareIntensity: 0.75,
            FresnelIntensity: 0.22,
            PreferLightText: false),

        // Warm translucent amber glass (modern luxury evolution of classic yellow Sticky Notes)
        GlassStyleKind.Amber => new(
            BasePreset: LiquidGlassPreset.Frosted,
            BlurRadius: 28.0,
            RefractionThickness: 11.5,
            RefractionDistance: 0.020,
            Dispersion: 1.8,
            Tint: Color.FromArgb(128, 255, 232, 166),
            GlareIntensity: 0.72,
            FresnelIntensity: 0.20,
            PreferLightText: false),

        // Cool glacier smoked blue-slate glass
        GlassStyleKind.Regular => new(
            BasePreset: LiquidGlassPreset.Dark,
            BlurRadius: 26.0,
            RefractionThickness: 12.0,
            RefractionDistance: 0.022,
            Dispersion: 2.2,
            Tint: Color.FromArgb(136, 18, 36, 62),
            GlareIntensity: 0.75,
            FresnelIntensity: 0.24,
            PreferLightText: true),

        // High-refraction crystal water-drop optical lens (seamless C2 Lamé p=3 bevel + unified crystal light mist)
        GlassStyleKind.Lens => new(
            BasePreset: LiquidGlassPreset.Lens,
            BlurRadius: 2.8,
            RefractionThickness: 28.0,
            RefractionDistance: 0.07,
            Dispersion: 11.0,
            Tint: Color.FromArgb(14, 255, 255, 255),
            GlareIntensity: 0.95,
            FresnelIntensity: 0.30,
            PreferLightText: false,
            BlurEdge: true,
            IndexOfRefraction: 1.50),

        // Refined light-mist translucent crystal (never raw 1px plastic wrap or edge striping!)
        GlassStyleKind.Clear => new(
            BasePreset: LiquidGlassPreset.Regular,
            BlurRadius: 16.0,
            RefractionThickness: 12.5,
            RefractionDistance: 0.024,
            Dispersion: 2.4,
            Tint: Color.FromArgb(88, 18, 24, 36),
            GlareIntensity: 0.72,
            FresnelIntensity: 0.22,
            PreferLightText: true),

        _ => GetRecipe(GlassStyleKind.Dark)
    };

    public static LiquidGlassPreset ToPreset(GlassStyleKind kind) => GetRecipe(kind).BasePreset;

    public static Color? GetCustomTint(GlassStyleKind kind) => GetRecipe(kind).Tint;

    public static string GetDisplayName(GlassStyleKind kind) => kind switch
    {
        GlassStyleKind.Lens => "水滴透镜 Lens",
        GlassStyleKind.Clear => "轻雾晶透 Clear",
        GlassStyleKind.Regular => "深海冰蓝 Glacier",
        GlassStyleKind.Amber => "暖琥珀 Amber",
        GlassStyleKind.Frosted => "奶油霜雾 Frosted",
        GlassStyleKind.Dark => "极夜黑曜 Dark（推荐）",
        _ => "极夜黑曜 Dark"
    };

    public static Color GetSwatchColor(GlassStyleKind kind) => kind switch
    {
        GlassStyleKind.Lens => Color.Parse("#67E8F9"),
        GlassStyleKind.Clear => Color.Parse("#CBD5E1"),
        GlassStyleKind.Regular => Color.Parse("#3B82F6"),
        GlassStyleKind.Amber => Color.Parse("#FCD34D"),
        GlassStyleKind.Frosted => Color.Parse("#F8FAFC"),
        GlassStyleKind.Dark => Color.Parse("#1E293B"),
        _ => Color.Parse("#1E293B")
    };

    /// <summary>
    /// Decides whether foreground text should be crisp white (true) or deep slate ink (false).
    /// With refined translucent tints, each preset has crisp guaranteed readability everywhere.
    /// </summary>
    public static bool ShouldUseLightText(GlassStyleKind kind, double backdropLuminance, bool adaptive)
    {
        if (kind is GlassStyleKind.Dark or GlassStyleKind.Regular) return true;
        if (kind is GlassStyleKind.Frosted or GlassStyleKind.Amber) return false;
        if (kind == GlassStyleKind.Lens) return !adaptive || backdropLuminance < 0.56;
        // Clear adapts gracefully on ultra-bright pages while staying crisp white on medium/dark wallpapers
        return !adaptive || backdropLuminance < 0.72;
    }
}
