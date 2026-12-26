using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using GlassNote.Controls;
using GlassNote.Models;
using GlassNote.Services;
using LiquidGlassAvaloniaUI;

namespace GlassNote.Views;

public partial class NotesDrawerWindow : Window
{
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI");
    private readonly AppCoordinator _coordinator;
    private bool _suppressCheckEvent;

    // VSync-locked phase-aligned direct drag state
    private bool _isDragging;
    private bool _dragFrameScheduled;
    private bool _dragRenderInFlight;
    private long _dragRenderIssuedMs;
    private IntPtr _cachedHwnd;
    private Win32Interop.POINT _dragStartCursorPx;
    private PixelPoint _dragStartWinPos;
    private PixelPoint _lastDragRequestedPos;
    private PixelPoint _lastDragAppliedPos;
    private static readonly System.Diagnostics.Stopwatch DragClock = System.Diagnostics.Stopwatch.StartNew();

    private LiveGlassBackdropControl DrawerBackdrop = null!;
    private LiquidGlassSurface DrawerGlass = null!;
    private TextBlock VersionBadgeText = null!;
    private TextBox SearchBox = null!;
    private StackPanel NotesListHost = null!;
    private CheckBox ChkAutoStart = null!;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        DrawerBackdrop = this.FindControl<LiveGlassBackdropControl>(nameof(DrawerBackdrop))!;
        DrawerGlass = this.FindControl<LiquidGlassSurface>(nameof(DrawerGlass))!;
        VersionBadgeText = this.FindControl<TextBlock>(nameof(VersionBadgeText))!;
        SearchBox = this.FindControl<TextBox>(nameof(SearchBox))!;
        NotesListHost = this.FindControl<StackPanel>(nameof(NotesListHost))!;
        ChkAutoStart = this.FindControl<CheckBox>(nameof(ChkAutoStart))!;
    }

    public NotesDrawerWindow()
    {
        InitializeComponent();
        _coordinator = AppCoordinator.Current!;
    }

    public NotesDrawerWindow(AppCoordinator coordinator)
    {
        InitializeComponent();
        _coordinator = coordinator;

        Opened += OnWindowOpened;
        Closed += OnWindowClosed;
        PositionChanged += (_, _) =>
        {
            if (_isDragging) return;
            UpdateTrackedBackdropBounds();
            DesktopBackdropService.Shared.NotifyNoteRepositioned();
            InvalidateBackdrop();
        };
        SizeChanged += (_, _) =>
        {
            UpdateTrackedBackdropBounds();
            DesktopBackdropService.Shared.NotifyNoteRepositioned();
            InvalidateBackdrop();
        };

        _coordinator.Storage.DatabaseChanged += OnDatabaseChanged;
        _coordinator.StateChanged += OnDatabaseChanged;
        DesktopBackdropService.Shared.FrameUpdated += OnBackdropFrameUpdated;

        PositionNearBottomRight();
        RefreshNotes();
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        _cachedHwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (_cachedHwnd != IntPtr.Zero)
            Win32Interop.DisableDwmWindowFrame(_cachedHwnd);
        UpdateTrackedBackdropBounds();
        if (_cachedHwnd != IntPtr.Zero)
            DesktopBackdropService.Shared.RegisterExcludedWindow(_cachedHwnd);
        RefreshNotes();
        InvalidateBackdrop();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_isDragging) EndDirectDrag(null);
        if (_cachedHwnd != IntPtr.Zero)
            DesktopBackdropService.Shared.UnregisterExcludedWindow(_cachedHwnd);
        DesktopBackdropService.Shared.UnregisterWindowBounds(GetHashCode());
        _coordinator.Storage.DatabaseChanged -= OnDatabaseChanged;
        _coordinator.StateChanged -= OnDatabaseChanged;
        DesktopBackdropService.Shared.FrameUpdated -= OnBackdropFrameUpdated;
    }

    private PixelRect GetPhysicalWindowBounds()
    {
        if (_cachedHwnd != IntPtr.Zero && Win32Interop.TryGetWindowPhysicalRect(_cachedHwnd, out var winRect))
            return winRect;

        double scale = RenderScaling > 0 ? RenderScaling : 1.0;
        return new PixelRect(Position.X, Position.Y, Math.Max(16, (int)Math.Round(Width * scale)), Math.Max(16, (int)Math.Round(Height * scale)));
    }

    private void UpdateTrackedBackdropBounds()
    {
        DesktopBackdropService.Shared.RegisterWindowBounds(GetHashCode(), GetPhysicalWindowBounds(), _cachedHwnd);
    }

    private void OnBackdropFrameUpdated(PixelRect dirtyScreenRect)
    {
        if (!IsVisible || _isDragging) return;
        if (!GetPhysicalWindowBounds().Intersects(dirtyScreenRect)) return;
        InvalidateBackdrop();
    }

    private void PositionNearBottomRight()
    {
        var screen = Win32Interop.GetVirtualScreenRect();
        double scale = RenderScaling > 0 ? RenderScaling : 1.25;
        int physW = (int)Math.Round(Width * scale);
        int physH = (int)Math.Round(Height * scale);
        Position = new PixelPoint(
            Math.Max(screen.Left + 40, screen.Right - physW - 24),
            Math.Max(screen.Top + 40, screen.Bottom - physH - 64));
    }

    private void InvalidateBackdrop()
    {
        DrawerBackdrop.InvalidateVisual();
        DrawerGlass.InvalidateVisual();
    }

    private void OnDatabaseChanged()
    {
        Dispatcher.UIThread.Post(RefreshNotes);
    }

    public void RefreshNotes()
    {
        _suppressCheckEvent = true;
        ChkAutoStart.IsChecked = _coordinator.Storage.Database.Settings.AutoStart;
        _suppressCheckEvent = false;

        var ver = typeof(NotesDrawerWindow).Assembly.GetName().Version;
        VersionBadgeText.Text = ver is not null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v1.1.0";

        string query = SearchBox.Text?.Trim() ?? string.Empty;
        var notes = _coordinator.Storage.Database.Notes
            .Where(n => !n.IsDeleted)
            .OrderByDescending(n => n.IsPinned)
            .ThenByDescending(n => n.UpdatedAt)
            .ToList();

        if (!string.IsNullOrEmpty(query))
        {
            notes = notes.Where(n =>
                n.Blocks.Any(b => b.Text.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        NotesListHost.Children.Clear();

        if (notes.Count == 0)
        {
            NotesListHost.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(query) ? "还没有便签，点右上角 + 新建一张吧" : $"没有找到包含「{query}」的便签",
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.Parse("#94A3B8")),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 48, 0, 0)
            });
            return;
        }

        foreach (var note in notes)
        {
            NotesListHost.Children.Add(BuildNoteCard(note));
        }
    }

    private Control BuildNoteCard(NoteDocument note)
    {
        var swatch = GlassStyleMetadata.GetSwatchColor(note.Style);

        var card = new Border
        {
            Background = new SolidColorBrush(Color.Parse(note.IsOpen ? "#22FFFFFF" : "#12FFFFFF")),
            BorderBrush = new SolidColorBrush(Color.Parse(note.IsOpen ? "#38FFFFFF" : "#1CFFFFFF")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12, 10),
            Cursor = new Cursor(StandardCursorType.Hand)
        };

        var grid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto")
        };

        var dot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = new SolidColorBrush(swatch),
            Stroke = new SolidColorBrush(Color.Parse("#66FFFFFF")),
            StrokeThickness = 0.8,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 10, 0)
        };
        grid.Children.Add(dot);

        var textStack = new StackPanel { Spacing = 3 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        titleRow.Children.Add(new TextBlock
        {
            Text = note.DisplayTitle,
            FontFamily = UiFont,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            MaxWidth = 240,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        if (note.IsPinned)
        {
            titleRow.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#2E38BDF8")),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(5, 1),
                Child = new TextBlock { Text = "置顶", FontFamily = UiFont, FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#7DD3FC")) }
            });
        }

        textStack.Children.Add(titleRow);
        textStack.Children.Add(new TextBlock
        {
            Text = note.DisplaySnippet,
            FontFamily = UiFont,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.Parse("#94A3B8")),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        var rightStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 6,
            Margin = new Thickness(8, 0, 0, 0)
        };
        rightStack.Children.Add(new TextBlock
        {
            Text = note.RelativeTimeLabel,
            FontFamily = UiFont,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#64748B")),
            HorizontalAlignment = HorizontalAlignment.Right
        });

        var delBtn = new Button
        {
            Content = "删除",
            FontFamily = UiFont,
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.Parse("#FCA5A5")),
            Background = new SolidColorBrush(Color.Parse("#22EF4444")),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        delBtn.Click += (_, ev) =>
        {
            ev.Handled = true;
            _coordinator.DeleteNote(note);
        };
        rightStack.Children.Add(delBtn);

        Grid.SetColumn(rightStack, 2);
        grid.Children.Add(rightStack);

        card.Child = grid;
        card.PointerPressed += (_, ev) =>
        {
            if (ev.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
                _coordinator.OpenNoteWindow(note, activate: true);
        };

        return card;
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Button) return;
        if (!Win32Interop.GetCursorPos(out _dragStartCursorPx)) return;

        e.Handled = true;
        _isDragging = true;
        _dragRenderInFlight = false;
        _cachedHwnd = _cachedHwnd != IntPtr.Zero ? _cachedHwnd : (TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        _dragStartWinPos = Position;
        _lastDragRequestedPos = Position;
        _lastDragAppliedPos = Position;
        DrawerBackdrop.OnBackdropRendered = OnDrawerBackdropRendered;
        DesktopBackdropService.Shared.SetInteractiveDrag(true);
        e.Pointer.Capture(sender as Control ?? this);
        ScheduleDragFrame();
    }

    private void OnHeaderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging) return;
        e.Handled = true;
        ScheduleDragFrame();
    }

    private void OnHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging) return;
        e.Handled = true;
        EndDirectDrag(e.Pointer);
    }

    private void OnHeaderPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_isDragging) return;
        EndDirectDrag(null);
    }

    private void ScheduleDragFrame()
    {
        if (_dragFrameScheduled || !_isDragging) return;
        _dragFrameScheduled = true;
        RequestAnimationFrame(OnDragAnimationFrame);
    }

    private void OnDragAnimationFrame(TimeSpan _)
    {
        _dragFrameScheduled = false;
        if (!_isDragging) return;

        if (_dragRenderInFlight)
        {
            if (DragClock.ElapsedMilliseconds - _dragRenderIssuedMs < 36)
            {
                ScheduleDragFrame();
                return;
            }
            _dragRenderInFlight = false;
            ApplyDraggedPosition(_lastDragRequestedPos);
        }

        if (Win32Interop.GetCursorPos(out var cur))
        {
            int tx = _dragStartWinPos.X + (cur.X - _dragStartCursorPx.X);
            int ty = _dragStartWinPos.Y + (cur.Y - _dragStartCursorPx.Y);
            var target = new PixelPoint(tx, ty);
            if (target != _lastDragRequestedPos)
            {
                _lastDragRequestedPos = target;
                double scale = RenderScaling > 0 ? RenderScaling : 1.0;
                int padPx = (int)Math.Round(8.0 * scale);
                DrawerBackdrop.OverrideScreenOrigin = new PixelPoint(tx + padPx, ty + padPx);
                _dragRenderInFlight = true;
                _dragRenderIssuedMs = DragClock.ElapsedMilliseconds;
                InvalidateBackdrop();
            }
        }

        if (_isDragging) ScheduleDragFrame();
    }

    private void OnDrawerBackdropRendered(PixelPoint _)
    {
        if (!_isDragging) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isDragging) return;
            _dragRenderInFlight = false;
            ApplyDraggedPosition(_lastDragRequestedPos);
        }, DispatcherPriority.Send);
    }

    private void ApplyDraggedPosition(PixelPoint target)
    {
        if (target == _lastDragAppliedPos) return;
        _lastDragAppliedPos = target;
        if (_cachedHwnd != IntPtr.Zero)
            Win32Interop.MoveWindowFast(_cachedHwnd, target.X, target.Y);
        else
            Position = target;
    }

    private void EndDirectDrag(IPointer? pointer)
    {
        if (!_isDragging) return;
        _isDragging = false;
        _dragFrameScheduled = false;
        _dragRenderInFlight = false;
        pointer?.Capture(null);
        DrawerBackdrop.OnBackdropRendered = null;
        DrawerBackdrop.OverrideScreenOrigin = null;

        ApplyDraggedPosition(_lastDragRequestedPos);
        Position = _lastDragAppliedPos;
        UpdateTrackedBackdropBounds();
        DesktopBackdropService.Shared.NotifyNoteRepositioned();
        DesktopBackdropService.Shared.SetInteractiveDrag(false);

        InvalidateBackdrop();
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e) => RefreshNotes();
    private void OnNewNoteClick(object? sender, RoutedEventArgs e) => _coordinator.CreateAndOpenNote();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    private void OnOpenFolderClick(object? sender, RoutedEventArgs e) => _coordinator.OpenDataFolder();
    private void OnExitAppClick(object? sender, RoutedEventArgs e) => _coordinator.Shutdown();

    private void OnAutoStartChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressCheckEvent) return;
        _coordinator.SetAutoStart(ChkAutoStart.IsChecked == true);
    }
}
