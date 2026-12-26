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
    private NotesDrawerWindow? _drawerWindow;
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
        // Always boot into full live cross-app DXGI refraction!
        // Screenshot compatibility mode is a session-only toggle so users never get silently trapped
        // in static wallpaper fallback after restarting the app.
        if (Storage.Database.Settings.AllowScreenCapture)
        {
            Storage.Database.Settings.AllowScreenCapture = false;
            Storage.ScheduleSave(notifyUi: false);
        }
        DesktopBackdropService.Shared.Start(allowScreenCapture: false);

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

        // Start global hotkeys right after the first window is presented so boot latency stays minimal
        Dispatcher.UIThread.Post(() => Hotkeys.Start(), DispatcherPriority.Background);
    }

    public NoteWindow OpenNoteWindow(NoteDocument note, bool activate = true)
    {
        if (_openWindows.TryGetValue(note.Id, out var existing))
        {
            existing.Show();
            if (activate) existing.Activate();
            return existing;
        }

        note.IsOpen = true;
        note.IsDeleted = false;

        // Smart default cascading position for brand-new notes
        if (note.X == int.MinValue || note.Y == int.MinValue)
        {
            var screen = Win32Interop.GetVirtualScreenRect();
            int offset = (_openWindows.Count % 6) * 34;
            note.X = Math.Max(screen.Left + 60, screen.Right - (int)note.Width - 110 - offset);
            note.Y = screen.Top + 90 + offset;
        }

        var win = new NoteWindow(note, this);
        _openWindows[note.Id] = win;
        win.Closed += (_, _) =>
        {
            _openWindows.Remove(note.Id);
            if (!_isShuttingDown)
            {
                note.IsOpen = false;
                Storage.ScheduleSave();
                StateChanged?.Invoke();
            }
        };

        win.Show();
        if (activate) win.Activate();

        Storage.ScheduleSave();
        StateChanged?.Invoke();
        return win;
    }

    public NoteWindow CreateAndOpenNote(GlassStyleKind? styleOverride = null, NoteWindow? nearWindow = null)
    {
        var note = Storage.CreateNewNote(styleOverride);
        if (nearWindow is not null)
        {
            note.X = nearWindow.Position.X + 36;
            note.Y = nearWindow.Position.Y + 36;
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

    public void ToggleNotesDrawer()
    {
        if (_drawerWindow is not null && _drawerWindow.IsVisible)
        {
            _drawerWindow.Close();
            return;
        }
        ShowNotesDrawer();
    }

    public void ShowNotesDrawer()
    {
        if (_drawerWindow is not null)
        {
            _drawerWindow.RefreshNotes();
            _drawerWindow.Show();
            _drawerWindow.Activate();
            return;
        }

        _drawerWindow = new NotesDrawerWindow(this);
        _drawerWindow.Closed += (_, _) => _drawerWindow = null;
        _drawerWindow.Show();
        _drawerWindow.Activate();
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

    public void SetAllowScreenCapture(bool allow)
    {
        Storage.Database.Settings.AllowScreenCapture = allow;
        // Session-only toggle: do NOT persist AllowScreenCapture=true across restarts
        DesktopBackdropService.Shared.SetAllowScreenCapture(allow);

        foreach (var win in _openWindows.Values.ToList())
            win.ApplyCaptureAffinity(!allow);
        _drawerWindow?.ApplyCaptureAffinity(!allow);

        StateChanged?.Invoke();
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
        _drawerWindow?.Close();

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
