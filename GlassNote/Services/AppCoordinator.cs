using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using GlassNote.Models;
using GlassNote.Views;

namespace GlassNote.Services;

public sealed class AppCoordinator : IDisposable
{
    public static AppCoordinator? Current { get; private set; }

    private readonly IClassicDesktopStyleApplicationLifetime? _lifetime;
    private readonly Dictionary<string, NoteWindow> _openWindows = new();
    private NoteWindow? _lastActiveWindow;
    private bool _isShuttingDown;

    public NoteStorageService Storage { get; }
    public GlobalHotkeyService Hotkeys { get; }

    public event Action? StateChanged;

    public AppCoordinator(IClassicDesktopStyleApplicationLifetime? lifetime)
    {
        Current = this;
        _lifetime = lifetime;
        Storage = Program.PreloadedStorageTask is { } task
            ? task.GetAwaiter().GetResult()
            : new NoteStorageService();
        Hotkeys = new GlobalHotkeyService();
    }

    public void Start(bool startMinimizedToTray)
    {
        Hotkeys.SummonRequested += SummonAllOrDrawer;
        Hotkeys.NewNoteRequested += () => CreateAndOpenNote();

        if (!startMinimizedToTray)
        {
            var openNotes = Storage.Database.Notes.Where(n => !n.IsDeleted && n.IsOpen).ToList();
            if (openNotes.Count == 0)
            {
                var first = Storage.Database.Notes.FirstOrDefault(n => !n.IsDeleted);
                if (first is not null)
                {
                    first.IsOpen = true;
                    openNotes.Add(first);
                }
                else
                {
                    openNotes.Add(Storage.CreateNewNote());
                }
            }

            foreach (var note in openNotes)
            {
                OpenNoteWindow(note, activate: openNotes.Count == 1);
            }
        }

        // Launch the conflict-free Mag+DXGI engine & global hotkeys right AFTER the first window
        // is presented so MagInitialize/D3D11 never contend with Avalonia's initial show (~0.40s boot)!
        Dispatcher.UIThread.Post(() =>
        {
            DesktopBackdropService.Shared.Start();
            Hotkeys.Start();
        }, DispatcherPriority.Background);
    }

    public NoteWindow OpenNoteWindow(NoteDocument note, bool activate = true)
    {
        if (_openWindows.TryGetValue(note.Id, out var existing))
        {
            if (existing.IsManageMode)
                existing.SetManageMode(false);
            existing.Show();
            if (activate)
            {
                _lastActiveWindow = existing;
                existing.Activate();
            }
            return existing;
        }

        note.IsOpen = true;
        note.IsDeleted = false;

        // Smart default cascading position for brand-new notes (account for DPI scaling so it never overhangs right edge)
        if (note.X == int.MinValue || note.Y == int.MinValue)
        {
            var screen = Win32Interop.GetVirtualScreenRect();
            int estPhysW = (int)Math.Round((note.Width + 16) * 1.25);
            int offset = (_openWindows.Count % 6) * 34;
            note.X = Math.Max(screen.Left + 60, screen.Right - estPhysW - 80 - offset);
            note.Y = screen.Top + 90 + offset;
        }

        var win = new NoteWindow(note, this);
        _openWindows[note.Id] = win;
        win.Closed += (_, _) =>
        {
            _openWindows.Remove(note.Id);
            if (_lastActiveWindow == win)
                _lastActiveWindow = _openWindows.Values.FirstOrDefault();
            if (!_isShuttingDown)
            {
                note.IsOpen = false;
                Storage.ScheduleSave();
                StateChanged?.Invoke();
            }
        };

        win.Show();
        if (activate)
        {
            _lastActiveWindow = win;
            win.Activate();
        }

        Storage.ScheduleSave();
        StateChanged?.Invoke();
        return win;
    }

    public NoteWindow CreateAndOpenNote(GlassStyleKind? styleOverride = null, NoteWindow? nearWindow = null)
    {
        var note = Storage.CreateNewNote(styleOverride);
        nearWindow ??= _lastActiveWindow ?? _openWindows.Values.FirstOrDefault();
        if (nearWindow is not null && nearWindow.Screens.ScreenFromWindow(nearWindow) is { } screen)
        {
            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            int width = (int)Math.Ceiling((note.Width + 16) * scale);
            int height = (int)Math.Ceiling((note.Height + 16) * scale);
            int right = Math.Max(area.X, area.Right - width);
            int bottom = Math.Max(area.Y, area.Bottom - height);
            int gap = (int)Math.Ceiling(8 * scale);
            var occupied = _openWindows.Values.Where(w => w.IsVisible)
                .Select(w => new PixelRect(w.Position, PixelSize.FromSize(new Size(w.Width, w.Height), w.RenderScaling)))
                .ToArray();
            // Prefer a free spot near the source. Cascade only when the screen is crowded.
            var origin = nearWindow.Position;
            var xs = occupied.SelectMany(r => new[] { r.Right + gap, r.X - width - gap })
                .Append(origin.X).Append(area.X).Append(right).Distinct();
            var ys = occupied.SelectMany(r => new[] { r.Bottom + gap, r.Y - height - gap })
                .Append(origin.Y).Append(area.Y).Append(bottom).Distinct().ToArray();
            var candidates = from x in xs from y in ys
                             where x >= area.X && x <= right && y >= area.Y && y <= bottom
                             where !occupied.Any(r => r.Intersects(new PixelRect(x, y, width, height)))
                             orderby Math.Abs(x - origin.X) + Math.Abs(y - origin.Y)
                             select new PixelPoint(x, y);
            var position = candidates.FirstOrDefault(new PixelPoint(
                Math.Clamp(origin.X + 36, area.X, right), Math.Clamp(origin.Y + 36, area.Y, bottom)));
            note.X = position.X;
            note.Y = position.Y;
        }
        return OpenNoteWindow(note, activate: true);
    }

    public void CloseNoteWindow(NoteDocument note)
    {
        if (_openWindows.TryGetValue(note.Id, out var win))
        {
            win.Close();
        }
        else
        {
            note.IsOpen = false;
            Storage.ScheduleSave();
            StateChanged?.Invoke();
        }
    }

    public void DeleteNote(NoteDocument note)
    {
        if (_openWindows.TryGetValue(note.Id, out var win))
        {
            win.Close();
        }
        Storage.DeleteNotePermanently(note);
        StateChanged?.Invoke();
    }

    public void NotifyNoteActivated(NoteWindow win) => _lastActiveWindow = win;

    public void ToggleNotesDrawer()
    {
        var host = GetPreferredManageHostWindow(createIfNone: false);
        if (host is not null && host.IsVisible && host.IsManageMode)
        {
            host.SetManageMode(false);
            return;
        }
        ShowNotesDrawer();
    }

    public void ShowNotesDrawer()
    {
        var host = GetPreferredManageHostWindow(createIfNone: true);
        if (host is null) return;
        host.Show();
        host.SetManageMode(true);
        host.Activate();
    }

    private NoteWindow? GetPreferredManageHostWindow(bool createIfNone)
    {
        if (_lastActiveWindow is not null && _openWindows.ContainsValue(_lastActiveWindow))
            return _lastActiveWindow;

        var existing = _openWindows.Values.FirstOrDefault();
        if (existing is not null)
            return existing;

        if (!createIfNone)
            return null;

        var latest = Storage.Database.Notes
            .Where(n => !n.IsDeleted)
            .OrderByDescending(n => n.UpdatedAt)
            .FirstOrDefault() ?? Storage.CreateNewNote();

        return OpenNoteWindow(latest, activate: true);
    }

    public void SummonAllOrDrawer()
    {
        if (_openWindows.Count == 0)
        {
            var latest = Storage.Database.Notes.FirstOrDefault(n => !n.IsDeleted);
            if (latest is not null)
                OpenNoteWindow(latest, activate: true);
            else
                ShowNotesDrawer();
            return;
        }

        foreach (var win in _openWindows.Values.ToList())
        {
            win.Show();
            win.Activate();
        }
    }

    public void SetAutoStart(bool enable)
    {
        Storage.Database.Settings.AutoStart = enable;
        Win32Interop.SetAutoStart(enable);
        Storage.ScheduleSave(notifyUi: false);
        StateChanged?.Invoke();
    }

    public void OpenDataFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Storage.DataDirectory,
                UseShellExecute = true
            });
        }
        catch { }
    }

    public void Shutdown()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        foreach (var win in _openWindows.Values.ToList())
        {
            win.SyncWindowGeometryToModel();
            try { win.Close(); } catch { }
        }

        Storage.FlushNow();
        Dispose();
        _lifetime?.Shutdown();
    }

    public void Dispose()
    {
        Hotkeys.Dispose();
        DesktopBackdropService.Shared.Dispose();
        Storage.Dispose();
    }
}
