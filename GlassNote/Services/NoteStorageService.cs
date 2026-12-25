using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using GlassNote.Models;

namespace GlassNote.Services;

public sealed class NoteStorageService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _lock = new();
    private readonly Timer _saveTimer;
    private volatile bool _dirty;
    private bool _disposed;

    public string DataDirectory { get; }
    public string ImagesDirectory { get; }
    public string DatabasePath { get; }
    public NotesDatabase Database { get; private set; } = new();

    public event Action? DatabaseChanged;

    public NoteStorageService()
    {
        // Support portable sibling folder "GlassNoteData" if present; otherwise %LocalAppData%\GlassNote
        string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
        string portableDir = !string.IsNullOrEmpty(exeDir) ? Path.Combine(exeDir, "GlassNoteData") : string.Empty;

        DataDirectory = !string.IsNullOrEmpty(portableDir) && Directory.Exists(portableDir)
            ? portableDir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassNote");

        ImagesDirectory = Path.Combine(DataDirectory, "images");
        DatabasePath = Path.Combine(DataDirectory, "notes.json");

        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ImagesDirectory);

        _saveTimer = new Timer(_ => FlushNow(), null, Timeout.Infinite, Timeout.Infinite);
        Load();
    }

    public void Load()
    {
        lock (_lock)
        {
            if (File.Exists(DatabasePath))
            {
                try
                {
                    string json = File.ReadAllText(DatabasePath);
                    var loaded = JsonSerializer.Deserialize<NotesDatabase>(json, JsonOptions);
                    if (loaded is not null)
                    {
                        Database = loaded;
                        Database.Settings ??= new AppSettings();
                        Database.Notes ??= new List<NoteDocument>();
                        foreach (var n in Database.Notes)
                        {
                            n.Blocks ??= new List<NoteBlock>();
                            if (n.Blocks.Count == 0)
                                n.Blocks.Add(new NoteBlock { Kind = NoteBlockKind.Paragraph });
                        }
                        return;
                    }
                }
                catch
                {
                    // Backup corrupt file before recreating cleanly
                    try
                    {
                        File.Copy(DatabasePath, DatabasePath + $".bak_{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
                    }
                    catch { }
                }
            }

            // First launch: seed one clean, authentic starter Liquid Glass note
            Database = new NotesDatabase
            {
                Settings = new AppSettings
                {
                    DefaultStyle = GlassStyleKind.Frosted,
                    AllowScreenCapture = false,
                    AutoStart = Win32Interop.IsAutoStartEnabled(),
                    AdaptiveTextContrast = true
                },
                Notes =
                {
                    new NoteDocument
                    {
                        Style = GlassStyleKind.Frosted,
                        IsOpen = true,
                        IsPinned = false,
                        Width = 400,
                        Height = 470,
                        Blocks =
                        {
                            new NoteBlock { Kind = NoteBlockKind.Heading, Text = "GlassNote · 液态玻璃便签", IsBold = true },
                            new NoteBlock { Kind = NoteBlockKind.Todo, Text = "鼠标移开自动隐藏所有按钮，保持桌面纯净", IsChecked = true },
                            new NoteBlock { Kind = NoteBlockKind.Todo, Text = "拖动到 CLion / 浏览器上方体验实时光学折射", IsChecked = false, IsBold = true },
                            new NoteBlock { Kind = NoteBlockKind.Todo, Text = "双击顶部可折叠成悬浮药丸，点图钉一键置顶", IsChecked = false },
                            new NoteBlock { Kind = NoteBlockKind.Todo, Text = "支持 Ctrl+V 直接粘贴截图，行首输入 [] 自动变待办", IsChecked = false },
                            new NoteBlock { Kind = NoteBlockKind.Code, Text = "Alt+N 唤出便签  ·  Alt+Shift+N 快速新建" }
                        }
                    }
                }
            };
            FlushNow();
        }
    }

    public NoteDocument CreateNewNote(GlassStyleKind? styleOverride = null)
    {
        var note = new NoteDocument
        {
            Style = styleOverride ?? Database.Settings.DefaultStyle,
            IsOpen = true,
            IsPinned = false,
            IsCollapsed = false,
            Width = 390,
            Height = 450,
            CreatedAt = DateTime.Now,
            UpdatedAt = DateTime.Now,
            Blocks =
            {
                new NoteBlock { Kind = NoteBlockKind.Heading, Text = string.Empty, IsBold = true },
                new NoteBlock { Kind = NoteBlockKind.Paragraph, Text = string.Empty }
            }
        };

        lock (_lock)
        {
            Database.Notes.Insert(0, note);
        }
        ScheduleSave();
        return note;
    }

    public string SavePastedImage(byte[] pngBytes)
    {
        Directory.CreateDirectory(ImagesDirectory);
        string fileName = $"img_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}.png";
        string fullPath = Path.Combine(ImagesDirectory, fileName);
        File.WriteAllBytes(fullPath, pngBytes);
        return fileName;
    }

    public string? GetImageFullPath(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        string full = Path.Combine(ImagesDirectory, fileName);
        return File.Exists(full) ? full : null;
    }

    public void DeleteNotePermanently(NoteDocument note)
    {
        lock (_lock)
        {
            Database.Notes.Remove(note);
        }

        // Clean up images exclusively owned by this note
        foreach (var b in note.Blocks.Where(x => x.Kind == NoteBlockKind.Image && !string.IsNullOrEmpty(x.ImageFileName)))
        {
            try
            {
                string? p = GetImageFullPath(b.ImageFileName);
                if (p is not null) File.Delete(p);
            }
            catch { }
        }
        ScheduleSave();
    }

    public void ScheduleSave(bool notifyUi = true)
    {
        _dirty = true;
        if (!_disposed)
            _saveTimer.Change(350, Timeout.Infinite);
        if (notifyUi)
            DatabaseChanged?.Invoke();
    }

    public void FlushNow()
    {
        if (!_dirty) return;
        lock (_lock)
        {
            if (!_dirty) return;
            try
            {
                Directory.CreateDirectory(DataDirectory);
                string json = JsonSerializer.Serialize(Database, JsonOptions);
                string tmpPath = DatabasePath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, DatabasePath, overwrite: true);
                _dirty = false;
            }
            catch
            {
                // Keep _dirty true to retry on next save
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _saveTimer.Dispose();
        FlushNow();
    }
}
