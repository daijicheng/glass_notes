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

    private LiveGlassBackdropControl DrawerBackdrop = null!;
    private LiquidGlassSurface DrawerGlass = null!;
    private TextBlock BackendBadgeText = null!;
    private TextBox SearchBox = null!;
    private StackPanel NotesListHost = null!;
    private CheckBox ChkAllowCapture = null!;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        DrawerBackdrop = this.FindControl<LiveGlassBackdropControl>(nameof(DrawerBackdrop))!;
        DrawerGlass = this.FindControl<LiquidGlassSurface>(nameof(DrawerGlass))!;
        BackendBadgeText = this.FindControl<TextBlock>(nameof(BackendBadgeText))!;
        SearchBox = this.FindControl<TextBox>(nameof(SearchBox))!;
        NotesListHost = this.FindControl<StackPanel>(nameof(NotesListHost))!;
        ChkAllowCapture = this.FindControl<CheckBox>(nameof(ChkAllowCapture))!;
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
        PositionChanged += (_, _) => InvalidateBackdrop();
        SizeChanged += (_, _) => InvalidateBackdrop();

        _coordinator.Storage.DatabaseChanged += OnDatabaseChanged;
        _coordinator.StateChanged += OnDatabaseChanged;
        DesktopBackdropService.Shared.FrameUpdated += InvalidateBackdrop;

        PositionNearBottomRight();
        RefreshNotes();
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd != IntPtr.Zero)
            Win32Interop.DisableDwmWindowFrame(hwnd);
        ApplyCaptureAffinity(!_coordinator.Storage.Database.Settings.AllowScreenCapture);
        RefreshNotes();
        InvalidateBackdrop();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _coordinator.Storage.DatabaseChanged -= OnDatabaseChanged;
        _coordinator.StateChanged -= OnDatabaseChanged;
        DesktopBackdropService.Shared.FrameUpdated -= InvalidateBackdrop;
    }

    public void ApplyCaptureAffinity(bool excludeFromCapture)
    {
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle != IntPtr.Zero)
            Win32Interop.SetExcludeFromCapture(handle, excludeFromCapture);
        InvalidateBackdrop();
    }

    private void PositionNearBottomRight()
    {
        var screen = Win32Interop.GetVirtualScreenRect();
        Position = new PixelPoint(
            Math.Max(screen.Left + 40, screen.Right - (int)Width - 24),
            Math.Max(screen.Top + 40, screen.Bottom - (int)Height - 64));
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
        ChkAllowCapture.IsChecked = _coordinator.Storage.Database.Settings.AllowScreenCapture;
        _suppressCheckEvent = false;

        BackendBadgeText.Text = _coordinator.Storage.Database.Settings.AllowScreenCapture
            ? "· 截屏兼容模式"
            : $"· {DesktopBackdropService.Shared.ActiveBackendName}";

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
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e) => RefreshNotes();
    private void OnNewNoteClick(object? sender, RoutedEventArgs e) => _coordinator.CreateAndOpenNote();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    private void OnOpenFolderClick(object? sender, RoutedEventArgs e) => _coordinator.OpenDataFolder();
    private void OnExitAppClick(object? sender, RoutedEventArgs e) => _coordinator.Shutdown();

    private void OnAllowCaptureChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressCheckEvent) return;
        _coordinator.SetAllowScreenCapture(ChkAllowCapture.IsChecked == true);
    }
}
