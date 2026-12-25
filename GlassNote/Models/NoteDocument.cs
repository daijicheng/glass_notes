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
    Dark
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
    public GlassStyleKind Style { get; set; } = GlassStyleKind.Regular;
    public bool IsPinned { get; set; }
    public bool IsCollapsed { get; set; }
    public bool IsOpen { get; set; } = true;
    public bool IsDeleted { get; set; }

    public int X { get; set; } = int.MinValue;
    public int Y { get; set; } = int.MinValue;
    public double Width { get; set; } = 390;
    public double Height { get; set; } = 460;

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
    public GlassStyleKind DefaultStyle { get; set; } = GlassStyleKind.Regular;
    public bool AllowScreenCapture { get; set; } = false;
    public bool AutoStart { get; set; } = false;
    public bool AdaptiveTextContrast { get; set; } = true;
}

public sealed class NotesDatabase
{
    public int Version { get; set; } = 1;
    public AppSettings Settings { get; set; } = new();
    public List<NoteDocument> Notes { get; set; } = new();
}

public static class GlassStyleMetadata
{
    public static LiquidGlassPreset ToPreset(GlassStyleKind kind) => kind switch
    {
        GlassStyleKind.Clear => LiquidGlassPreset.Clear,
        GlassStyleKind.Regular => LiquidGlassPreset.Regular,
        GlassStyleKind.Amber => LiquidGlassPreset.Frosted,
        GlassStyleKind.Frosted => LiquidGlassPreset.Frosted,
        GlassStyleKind.Dark => LiquidGlassPreset.Dark,
        _ => LiquidGlassPreset.Regular
    };

    public static Color? GetCustomTint(GlassStyleKind kind) => kind switch
    {
        GlassStyleKind.Amber => Color.FromArgb(52, 255, 204, 88),
        _ => null
    };

    public static string GetDisplayName(GlassStyleKind kind) => kind switch
    {
        GlassStyleKind.Clear => "清透 Clear",
        GlassStyleKind.Regular => "冰川 Regular",
        GlassStyleKind.Amber => "暖琥珀 Amber",
        GlassStyleKind.Frosted => "霜雾 Frosted",
        GlassStyleKind.Dark => "极夜 Dark",
        _ => "冰川 Regular"
    };

    public static Color GetSwatchColor(GlassStyleKind kind) => kind switch
    {
        GlassStyleKind.Clear => Color.Parse("#E8F4FF"),
        GlassStyleKind.Regular => Color.Parse("#60A5FA"),
        GlassStyleKind.Amber => Color.Parse("#FCD34D"),
        GlassStyleKind.Frosted => Color.Parse("#CBD5E1"),
        GlassStyleKind.Dark => Color.Parse("#1E293B"),
        _ => Color.Parse("#60A5FA")
    };

    /// <summary>
    /// Decides whether foreground text should be crisp white (true) or deep slate ink (false)
    /// based on the glass preset and measured real-time backdrop luminance (0.0 dark .. 1.0 bright).
    /// </summary>
    public static bool ShouldUseLightText(GlassStyleKind kind, double backdropLuminance, bool adaptive)
    {
        if (kind == GlassStyleKind.Dark) return true;
        if (kind == GlassStyleKind.Amber) return backdropLuminance < 0.24 && adaptive;
        if (!adaptive) return false;
        // Clear/Regular/Frosted adapt smoothly to dark IDEs (CLion) vs bright wallpaper/docs
        double threshold = kind switch
        {
            GlassStyleKind.Clear => 0.52,
            GlassStyleKind.Regular => 0.44,
            GlassStyleKind.Frosted => 0.36,
            _ => 0.44
        };
        return backdropLuminance < threshold;
    }
}
