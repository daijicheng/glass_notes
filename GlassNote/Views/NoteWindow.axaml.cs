using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GlassNote.Controls;
using GlassNote.Models;
using GlassNote.Services;
using LiquidGlassAvaloniaUI;

namespace GlassNote.Views;

public partial class NoteWindow : Window
{
    private Grid WindowRootGrid = null!;
    private AtomicDragCaptureOverlay DragCopyOverlay = null!;
    private Grid ExpandedRoot = null!;
    private Grid EditorViewLayer = null!;
    private ThemeVariantScope ManageThemeScope = null!;
    private Border ManageViewLayer = null!;
    private Button BtnManageBack = null!;
    private Avalonia.Controls.Shapes.Path IconManageBack = null!;
    private TextBlock ManageTitleText = null!;
    private TextBlock ManageVersionText = null!;
    private Border ManageSearchBoxBorder = null!;
    private Avalonia.Controls.Shapes.Path IconManageSearch = null!;
    private TextBox ManageSearchBox = null!;
    private StackPanel ManageNotesListHost = null!;
    private Border ManageFooterBorder = null!;
    private CheckBox ManageChkAutoStart = null!;
    private Button BtnManageDataFolder = null!;
    private Button BtnManageExit = null!;
    private LiveGlassBackdropControl LiveBackdrop = null!;
    private LiquidGlassSurface GlassHost = null!;
    private ScrollViewer ContentScroll = null!;
    private StackPanel BlocksHost = null!;
    private Grid TopChromeBar = null!;
    private Button BtnNewNote = null!;
    private Avalonia.Controls.Shapes.Path IconNewNote = null!;
    private Button BtnDrawer = null!;
    private Avalonia.Controls.Shapes.Path IconDrawer = null!;
    private Border DragHandlePill = null!;
    private Button BtnPin = null!;
    private Avalonia.Controls.Shapes.Path IconPin = null!;
    private Button BtnPalette = null!;
    private Button BtnCollapse = null!;
    private Avalonia.Controls.Shapes.Path IconCollapse = null!;
    private Button BtnClose = null!;
    private Avalonia.Controls.Shapes.Path IconClose = null!;
    private LiquidGlassSurface PalettePopover = null!;
    private StackPanel PaletteSwatchesHost = null!;
    private LiquidGlassSurface BottomToolbarPill = null!;
    private Button FmtBold = null!;
    private TextBlock LblBold = null!;
    private Button FmtItalic = null!;
    private TextBlock LblItalic = null!;
    private Button FmtUnderline = null!;
    private TextBlock LblUnderline = null!;
    private Button FmtStrike = null!;
    private TextBlock LblStrike = null!;
    private Border ToolbarDivider = null!;
    private Button FmtTodo = null!;
    private Avalonia.Controls.Shapes.Path IconFmtTodo = null!;
    private Button FmtBullet = null!;
    private Avalonia.Controls.Shapes.Path IconFmtBullet = null!;
    private Button FmtHeading = null!;
    private TextBlock LblHeading = null!;
    private Button FmtCode = null!;
    private Avalonia.Controls.Shapes.Path IconFmtCode = null!;
    private Button FmtImage = null!;
    private Avalonia.Controls.Shapes.Path IconFmtImage = null!;
    private Grid CollapsedRoot = null!;
    private LiveGlassBackdropControl CollapsedBackdrop = null!;
    private LiquidGlassSurface CollapsedGlass = null!;
    private Avalonia.Controls.Shapes.Path CollapsedPinIcon = null!;
    private TextBlock CollapsedTitleText = null!;
    private Border CollapsedBadge = null!;
    private TextBlock CollapsedBadgeText = null!;
    private Avalonia.Controls.Shapes.Path IconExpandPill = null!;

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
        WindowRootGrid = this.FindControl<Grid>(nameof(WindowRootGrid))!;
        DragCopyOverlay = this.FindControl<AtomicDragCaptureOverlay>(nameof(DragCopyOverlay))!;
        ExpandedRoot = this.FindControl<Grid>(nameof(ExpandedRoot))!;
        EditorViewLayer = this.FindControl<Grid>(nameof(EditorViewLayer))!;
        ManageThemeScope = this.FindControl<ThemeVariantScope>(nameof(ManageThemeScope))!;
        ManageViewLayer = this.FindControl<Border>(nameof(ManageViewLayer))!;
        BtnManageBack = this.FindControl<Button>(nameof(BtnManageBack))!;
        IconManageBack = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconManageBack))!;
        ManageTitleText = this.FindControl<TextBlock>(nameof(ManageTitleText))!;
        ManageVersionText = this.FindControl<TextBlock>(nameof(ManageVersionText))!;
        ManageSearchBoxBorder = this.FindControl<Border>(nameof(ManageSearchBoxBorder))!;
        IconManageSearch = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconManageSearch))!;
        ManageSearchBox = this.FindControl<TextBox>(nameof(ManageSearchBox))!;
        ManageNotesListHost = this.FindControl<StackPanel>(nameof(ManageNotesListHost))!;
        ManageFooterBorder = this.FindControl<Border>(nameof(ManageFooterBorder))!;
        ManageChkAutoStart = this.FindControl<CheckBox>(nameof(ManageChkAutoStart))!;
        BtnManageDataFolder = this.FindControl<Button>(nameof(BtnManageDataFolder))!;
        BtnManageExit = this.FindControl<Button>(nameof(BtnManageExit))!;
        LiveBackdrop = this.FindControl<LiveGlassBackdropControl>(nameof(LiveBackdrop))!;
        GlassHost = this.FindControl<LiquidGlassSurface>(nameof(GlassHost))!;
        ContentScroll = this.FindControl<ScrollViewer>(nameof(ContentScroll))!;
        BlocksHost = this.FindControl<StackPanel>(nameof(BlocksHost))!;
        TopChromeBar = this.FindControl<Grid>(nameof(TopChromeBar))!;
        BtnNewNote = this.FindControl<Button>(nameof(BtnNewNote))!;
        IconNewNote = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconNewNote))!;
        BtnDrawer = this.FindControl<Button>(nameof(BtnDrawer))!;
        IconDrawer = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconDrawer))!;
        DragHandlePill = this.FindControl<Border>(nameof(DragHandlePill))!;
        BtnPin = this.FindControl<Button>(nameof(BtnPin))!;
        IconPin = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconPin))!;
        BtnPalette = this.FindControl<Button>(nameof(BtnPalette))!;
        BtnCollapse = this.FindControl<Button>(nameof(BtnCollapse))!;
        IconCollapse = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconCollapse))!;
        BtnClose = this.FindControl<Button>(nameof(BtnClose))!;
        IconClose = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconClose))!;
        PalettePopover = this.FindControl<LiquidGlassSurface>(nameof(PalettePopover))!;
        PaletteSwatchesHost = this.FindControl<StackPanel>(nameof(PaletteSwatchesHost))!;
        BottomToolbarPill = this.FindControl<LiquidGlassSurface>(nameof(BottomToolbarPill))!;
        FmtBold = this.FindControl<Button>(nameof(FmtBold))!;
        LblBold = this.FindControl<TextBlock>(nameof(LblBold))!;
        FmtItalic = this.FindControl<Button>(nameof(FmtItalic))!;
        LblItalic = this.FindControl<TextBlock>(nameof(LblItalic))!;
        FmtUnderline = this.FindControl<Button>(nameof(FmtUnderline))!;
        LblUnderline = this.FindControl<TextBlock>(nameof(LblUnderline))!;
        FmtStrike = this.FindControl<Button>(nameof(FmtStrike))!;
        LblStrike = this.FindControl<TextBlock>(nameof(LblStrike))!;
        ToolbarDivider = this.FindControl<Border>(nameof(ToolbarDivider))!;
        FmtTodo = this.FindControl<Button>(nameof(FmtTodo))!;
        IconFmtTodo = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconFmtTodo))!;
        FmtBullet = this.FindControl<Button>(nameof(FmtBullet))!;
        IconFmtBullet = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconFmtBullet))!;
        FmtHeading = this.FindControl<Button>(nameof(FmtHeading))!;
        LblHeading = this.FindControl<TextBlock>(nameof(LblHeading))!;
        FmtCode = this.FindControl<Button>(nameof(FmtCode))!;
        IconFmtCode = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconFmtCode))!;
        FmtImage = this.FindControl<Button>(nameof(FmtImage))!;
        IconFmtImage = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconFmtImage))!;
        CollapsedRoot = this.FindControl<Grid>(nameof(CollapsedRoot))!;
        CollapsedBackdrop = this.FindControl<LiveGlassBackdropControl>(nameof(CollapsedBackdrop))!;
        CollapsedGlass = this.FindControl<LiquidGlassSurface>(nameof(CollapsedGlass))!;
        CollapsedPinIcon = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(CollapsedPinIcon))!;
        CollapsedTitleText = this.FindControl<TextBlock>(nameof(CollapsedTitleText))!;
        CollapsedBadge = this.FindControl<Border>(nameof(CollapsedBadge))!;
        CollapsedBadgeText = this.FindControl<TextBlock>(nameof(CollapsedBadgeText))!;
        IconExpandPill = this.FindControl<Avalonia.Controls.Shapes.Path>(nameof(IconExpandPill))!;
    }

    private const double OuterMargin = 8.0;
    private const double MinNoteWidth = 316.0;
    private const double MinNoteHeight = 230.0;
    private const double MaxNoteWidth = 1280.0;
    private const double MaxNoteHeight = 1120.0;
    private const double CollapsedPillWidth = 304.0;
    private const double CollapsedPillHeight = 46.0;
    private const int MagneticSnapPx = 14;

    // Custom frameless 8-way resize drag state (VSync-coalesced)
    private string? _resizeDir;
    private Win32Interop.POINT _resizeStartCursorPx;
    private PixelPoint _resizeStartWinPos;
    private double _resizeStartW;
    private double _resizeStartH;
    private bool _resizeFrameScheduled;

    // Atomic zero-desync drag state:
    // NoteWindow stays stationary during drag while rendering each target frame into AtomicDragProxy
    // via DirectComposition (single atomic Commit for BOTH offset and premultiplied pixels!).
    private AtomicDragProxy? _dragProxy;
    private bool _atomicDragActive;
    private DispatcherTimer? _dragHandoffTimer;
    private DispatcherTimer? _retireProxyTimer;
    private long _dragFrameSeq;
    private bool _isDragging;
    private bool _dragFrameScheduled;
    private int _dragRenderInFlight;
    private long _dragRenderIssuedMs;
    private IntPtr _cachedHwnd;
    private Win32Interop.POINT _dragStartCursorPx;
    private PixelPoint _dragStartWinPos;
    private PixelPoint _lastDragRequestedPos;
    private PixelPoint _lastDragAppliedPos;
    private static readonly System.Diagnostics.Stopwatch DragClock = System.Diagnostics.Stopwatch.StartNew();
    private DateTime _lastContrastEvalUtc = DateTime.MinValue;

    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private static readonly GlassStyleKind[] AllStyles =
    {
        GlassStyleKind.Lens,
        GlassStyleKind.Clear,
        GlassStyleKind.Regular,
        GlassStyleKind.Amber,
        GlassStyleKind.Frosted,
        GlassStyleKind.Dark
    };

    private readonly NoteDocument _note;
    private readonly AppCoordinator _coordinator;
    private readonly Dictionary<string, TextBox> _blockTextBoxes = new();
    private readonly Dictionary<string, Bitmap> _imageCache = new();
    private readonly DispatcherTimer _idleFadeTimer;
    private readonly DispatcherTimer _toolbarHideTimer;
    private readonly DispatcherTimer _snapSaveTimer;

    private NoteBlock? _focusedBlock;
    private bool _isPointerInside;
    private bool _useLightText;
    private bool _toolbarUseLightIcons;
    private bool _isApplyingGeometry;
    private bool _isRebuildingBlocks;
    private bool _isManageMode;
    private bool _suppressManageCheckEvent;
    private DateTime _lastHeaderClickUtc = DateTime.MinValue;

    public bool IsManageMode => _isManageMode;

    // VSync inertial smooth wheel scrolling state
    private double _wheelTargetOffsetY;
    private bool _wheelAnimRunning;
    private TimeSpan _lastWheelFrame;

    public NoteWindow()
    {
        InitializeComponent();
        _note = new NoteDocument();
        _coordinator = AppCoordinator.Current!;
        _idleFadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        _toolbarHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _snapSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
    }

    public NoteWindow(NoteDocument note, AppCoordinator coordinator)
    {
        InitializeComponent();
        _note = note;
        _coordinator = coordinator;

        _idleFadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        _idleFadeTimer.Tick += (_, _) =>
        {
            _idleFadeTimer.Stop();
            UpdateChromeVisibility();
        };

        // Disable BottomToolbarPill layout/GPU rendering only AFTER its 220ms fade-out transition completes!
        _toolbarHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _toolbarHideTimer.Tick += (_, _) =>
        {
            _toolbarHideTimer.Stop();
            if (!IsChromeShown())
                BottomToolbarPill.IsVisible = false;
        };

        _snapSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        _snapSaveTimer.Tick += (_, _) =>
        {
            _snapSaveTimer.Stop();
            SnapToScreenEdgesIfClose();
            SyncWindowGeometryToModel();
            _coordinator.Storage.ScheduleSave(notifyUi: false);
            EvaluateAdaptiveContrast(force: false);
        };

        BuildPaletteSwatches();
        ApplyGeometryFromModel();
        ApplyGlassPreset(forceRebuild: false);
        ApplyPinState();
        ApplyCollapseState(initial: true);

        Opened += OnWindowOpened;
        Closed += OnWindowClosed;
        PositionChanged += OnWindowMoved;
        SizeChanged += OnWindowResized;
        PointerEntered += OnWindowPointerEntered;
        PointerExited += OnWindowPointerExited;
        Deactivated += OnWindowDeactivated;
        Activated += (_, _) =>
        {
            _coordinator.NotifyNoteActivated(this);
            UpdateChromeVisibility();
            // When user clicks an unpinned note that was behind another app to bring it to front,
            // refresh its backdrop immediately so the newly-underneath app refracts via WGC FP16 HDR!
            DesktopBackdropService.Shared.RequestNoteRegionRefresh();
        };

        AddHandler(KeyDownEvent, OnGlobalPreviewKeyDown, RoutingStrategies.Tunnel);
        ContentScroll.AddHandler(PointerWheelChangedEvent, OnSmoothScrollWheel, RoutingStrategies.Tunnel);
        ContentScroll.PointerPressed += OnScrollBackgroundPressed;

        ExpandedRoot.AddHandler(DragDrop.DropEvent, OnFilesDropped);
        ExpandedRoot.AddHandler(DragDrop.DragOverEvent, OnFilesDragOver);

        _coordinator.Storage.DatabaseChanged += OnCoordinatorDataChanged;
        _coordinator.StateChanged += OnCoordinatorDataChanged;
        DesktopBackdropService.Shared.FrameUpdated += OnBackdropFrameUpdated;

        RebuildBlocksVisualTree();
        UpdateCollapsedSummary();
    }

    // =========================================================================
    // Lifecycle, Real-Time Cross-App Refraction & Adaptive Contrast
    // =========================================================================
    private void OnWindowOpened(object? sender, EventArgs e)
    {
        _cachedHwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (_cachedHwnd != IntPtr.Zero)
        {
            Win32Interop.ApplyStickyWindowStyle(_cachedHwnd);
            Win32Interop.DisableDwmWindowFrame(_cachedHwnd);
        }

        LiveBackdrop.NoteHandle = CollapsedBackdrop.NoteHandle = DragCopyOverlay.NoteHandle = _cachedHwnd;
        NoteLayers.Shared.Redraw += OnLayerRedraw;
        DragCopyOverlay.InvalidateVisual();
        // Register canonical Win32 physical bounds BEFORE registering excluded HWND
        UpdateTrackedBackdropBounds();
        if (_cachedHwnd != IntPtr.Zero)
            DesktopBackdropService.Shared.RegisterExcludedWindow(_cachedHwnd);

        UpdateChromeVisibility();
        InvalidateGlassVisuals();
        EvaluateAdaptiveContrast(force: true);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_isDragging) EndDirectDrag(null);
        if (_resizeDir is not null) FinishResize(null);
        _idleFadeTimer.Stop();
        _toolbarHideTimer.Stop();
        _snapSaveTimer.Stop();
        _dragHandoffTimer?.Stop();
        _retireProxyTimer?.Stop();
        DesktopBackdropService.Shared.SetInteractiveDrag(_cachedHwnd, false);
        ReleaseDragProxy();
        if (_cachedHwnd != IntPtr.Zero)
            DesktopBackdropService.Shared.UnregisterExcludedWindow(_cachedHwnd);
        DesktopBackdropService.Shared.UnregisterWindowBounds(GetHashCode());
        _coordinator.Storage.DatabaseChanged -= OnCoordinatorDataChanged;
        _coordinator.StateChanged -= OnCoordinatorDataChanged;
        NoteLayers.Shared.Redraw -= OnLayerRedraw;
        DesktopBackdropService.Shared.FrameUpdated -= OnBackdropFrameUpdated;
        SyncWindowGeometryToModel();

        foreach (var bmp in _imageCache.Values)
            bmp.Dispose();
        _imageCache.Clear();
    }

    private PixelRect GetPhysicalWindowBounds()
    {
        if (_cachedHwnd != IntPtr.Zero && Win32Interop.TryGetWindowPhysicalRect(_cachedHwnd, out var winRect))
            return winRect;

        double scale = RenderScaling > 0 ? RenderScaling : 1.0;
        int w = Math.Max(16, (int)Math.Round(Width * scale));
        int h = Math.Max(16, (int)Math.Round(Height * scale));
        return new PixelRect(Position.X, Position.Y, w, h);
    }

    private void UpdateTrackedBackdropBounds()
    {
        DesktopBackdropService.Shared.RegisterWindowBounds(GetHashCode(), GetPhysicalWindowBounds(), _cachedHwnd);
    }

    private bool _dragLayerDirty;

    private void OnLayerRedraw(IntPtr handle)
    {
        if (handle != _cachedHwnd || !IsVisible) return;
        if (_isDragging)
        {
            _dragLayerDirty = _atomicDragActive;
            return;
        }
        InvalidateGlassVisuals();
        DragCopyOverlay.InvalidateVisual();
    }

    private void OnBackdropFrameUpdated(PixelRect dirtyScreenRect)
    {
        if (!IsVisible || _isDragging || _resizeDir is not null) return;
        // Zero GPU redraws when screen animations happen outside this sticky note!
        if (!GetPhysicalWindowBounds().Intersects(dirtyScreenRect)) return;

        InvalidateGlassVisuals();

        // Event-driven adaptive contrast (0 idle timers!) throttled to 400ms
        var now = DateTime.UtcNow;
        if ((now - _lastContrastEvalUtc).TotalMilliseconds >= 400)
        {
            _lastContrastEvalUtc = now;
            EvaluateAdaptiveContrast(force: false);
        }
    }

    private void OnWindowMoved(object? sender, PixelPointEventArgs e)
    {
        // During VSync-locked direct drag or resize, our animation frame already updates the glass in lockstep!
        if (_isDragging || _resizeDir is not null) return;

        UpdateTrackedBackdropBounds();
        DesktopBackdropService.Shared.NotifyNoteRepositioned();
        InvalidateGlassVisuals();
        if (!_isApplyingGeometry)
        {
            _snapSaveTimer.Stop();
            _snapSaveTimer.Start();
        }
    }

    private void OnWindowResized(object? sender, SizeChangedEventArgs e)
    {
        UpdateDragHandleVisibility();
        if (_resizeDir is not null) return;

        UpdateTrackedBackdropBounds();
        DesktopBackdropService.Shared.NotifyNoteRepositioned();
        InvalidateGlassVisuals();
        if (!_isApplyingGeometry && !_note.IsCollapsed)
        {
            _snapSaveTimer.Stop();
            _snapSaveTimer.Start();
        }
    }

    private void UpdateDragHandleVisibility()
    {
        // On narrow cards (<332 DIP), hide DragHandlePill ONLY while TopChromeBar buttons are visible so it never crowds them;
        // in silent idle mode, keep the subtle centered drag pill visible at every width!
        double cardWidth = Math.Max(0, Width - OuterMargin * 2);
        DragHandlePill.IsVisible = !IsChromeShown() || cardWidth >= 332.0;
    }

    private void InvalidateGlassVisuals()
    {
        if (_note.IsCollapsed)
        {
            CollapsedBackdrop.InvalidateVisual();
            CollapsedGlass.InvalidateVisual();
        }
        else
        {
            LiveBackdrop.InvalidateVisual();
            GlassHost.InvalidateVisual();
        }
    }

    private void EvaluateAdaptiveContrast(bool force)
    {
        double lum = SampleCurrentBackdropLuminance();
        double toolbarLum = SampleBottomToolbarLuminance();

        bool adaptive = _coordinator.Storage.Database.Settings.AdaptiveTextContrast;
        bool desiredLight;
        if (force || _note.Style == GlassStyleKind.Dark)
        {
            desiredLight = GlassStyleMetadata.ShouldUseLightText(_note.Style, lum, adaptive);
        }
        else
        {
            // Hysteresis +/- 0.05 prevents flicker when positioned on a bright/dark seam
            double bias = _useLightText ? -0.05 : 0.05;
            desiredLight = GlassStyleMetadata.ShouldUseLightText(_note.Style, lum + bias, adaptive);
        }

        // Independent luminance probe for the bottom editing capsule so B/I/U/S icons are NEVER dark-on-dark!
        bool desiredToolbarLight = _note.Style == GlassStyleKind.Dark
            || desiredLight
            || toolbarLum < (_toolbarUseLightIcons ? 0.56 : 0.46);

        if (force || desiredLight != _useLightText || desiredToolbarLight != _toolbarUseLightIcons)
        {
            _useLightText = desiredLight;
            _toolbarUseLightIcons = desiredToolbarLight;
            ApplyAdaptivePaletteToUi();
        }
    }

    private double SampleCurrentBackdropLuminance()
    {
        double scale = RenderScaling > 0 ? RenderScaling : 1.0;
        int pad = (int)Math.Round(OuterMargin * scale);
        int w = Math.Max(16, (int)Math.Round((Width - OuterMargin * 2) * scale));
        int h = Math.Max(16, (int)Math.Round((Height - OuterMargin * 2) * scale));
        return DesktopBackdropService.Shared.SampleRegionLuminance(_cachedHwnd,
            new PixelRect(Position.X + pad, Position.Y + pad, w, h));
    }

    private double SampleBottomToolbarLuminance()
    {
        double scale = RenderScaling > 0 ? RenderScaling : 1.0;
        int pad = (int)Math.Round(OuterMargin * scale);
        int innerW = Math.Max(16, (int)Math.Round((Width - OuterMargin * 2) * scale));
        int innerH = Math.Max(16, (int)Math.Round((Height - OuterMargin * 2) * scale));
        int stripH = Math.Max(12, (int)Math.Round(56 * scale));
        int stripY = Position.Y + pad + Math.Max(0, innerH - stripH - (int)Math.Round(10 * scale));
        return DesktopBackdropService.Shared.SampleRegionLuminance(_cachedHwnd,
            new PixelRect(Position.X + pad + innerW / 6, stripY, Math.Max(16, innerW * 2 / 3), stripH));
    }

    private void ApplyGlassPreset(bool forceRebuild)
    {
        var recipe = GlassStyleMetadata.GetRecipe(_note.Style);

        ApplyRecipeToSurface(GlassHost, recipe, isCompactPill: false);
        ApplyRecipeToSurface(CollapsedGlass, recipe, isCompactPill: true);

        UpdatePaletteSwatchSelection();
        EvaluateAdaptiveContrast(force: true);
        if (forceRebuild) RebuildBlocksVisualTree();
        InvalidateGlassVisuals();
    }

    private static void ApplyRecipeToSurface(LiquidGlassSurface surface, GlassNoteRecipe r, bool isCompactPill)
    {
        surface.Preset = r.BasePreset;
        surface.BlurRadius = isCompactPill ? Math.Min(r.BlurRadius, 18.0) : r.BlurRadius;
        surface.BlurEdge = r.BlurEdge;
        surface.RefractionThickness = isCompactPill ? Math.Min(r.RefractionThickness, 18.0) : r.RefractionThickness;
        surface.RefractionDistance = isCompactPill ? Math.Min(r.RefractionDistance, 0.045) : r.RefractionDistance;
        surface.IndexOfRefraction = r.IndexOfRefraction;
        surface.Dispersion = r.Dispersion;
        surface.Tint = r.Tint;
        surface.GlareIntensity = r.GlareIntensity;
        surface.FresnelIntensity = r.FresnelIntensity;
        // Disable internal pre-backdrop shadow so OpticalHostControl's rectangular BackdropEffect AABB
        // never produces sharp grey corner triangles on transparent desktop windows!
        surface.ShadowExpand = 0;
        surface.ShadowIntensity = 0;
        surface.ShadowOffset = default;
    }

    private void ApplyAdaptivePaletteToUi()
    {
        var iconStroke = _useLightText ? Brush("#E2E8F0") : Brush("#334155");
        var topBtnBg = _useLightText ? Brush("#1DFFFFFF") : Brush("#2CFFFFFF");
        var topBtnBorder = _useLightText ? Brush("#28FFFFFF") : Brush("#44FFFFFF");

        foreach (var btn in new[] { BtnNewNote, BtnDrawer, BtnPalette, BtnCollapse, BtnClose })
        {
            btn.Background = topBtnBg;
            btn.BorderBrush = topBtnBorder;
            btn.BorderThickness = new Thickness(0.8);
        }

        IconNewNote.Stroke = iconStroke;
        IconDrawer.Stroke = iconStroke;
        IconCollapse.Stroke = iconStroke;
        IconClose.Stroke = iconStroke;
        IconExpandPill.Stroke = iconStroke;
        DragHandlePill.Background = _useLightText ? Brush("#FFFFFFFF") : Brush("#FF0F172A");

        CollapsedTitleText.Foreground = _useLightText ? Brush("#F8FAFC") : Brush("#0F172A");
        CollapsedPinIcon.Fill = _note.IsPinned
            ? Brush("#38BDF8")
            : (_useLightText ? Brush("#94A3B8") : Brush("#475569"));

        // Keep the rich smoked Liquid Glass volume on the bottom capsule that the user loves!
        BottomToolbarPill.Preset = _toolbarUseLightIcons
            ? LiquidGlassPreset.Dark
            : LiquidGlassPreset.Frosted;

        ApplyPinState();
        UpdateToolbarButtonVisuals();

        // Update all live block text boxes & icons in-place without rebuilding controls
        foreach (var child in BlocksHost.Children)
        {
            if (child is Control c && c.Tag is NoteBlock blk)
                ApplyBlockColors(c, blk);
        }

        ApplyManageModePalette();
    }

    private void ApplyPinState()
    {
        Topmost = _note.IsPinned;
        if (_note.IsPinned)
        {
            BtnPin.Background = Brush("#380A84FF");
            BtnPin.BorderBrush = Brush("#8838BDF8");
            BtnPin.BorderThickness = new Thickness(1.0);
            IconPin.Fill = Brush("#38BDF8");
        }
        else
        {
            BtnPin.Background = _useLightText ? Brush("#1DFFFFFF") : Brush("#2CFFFFFF");
            BtnPin.BorderBrush = _useLightText ? Brush("#28FFFFFF") : Brush("#44FFFFFF");
            BtnPin.BorderThickness = new Thickness(0.8);
            IconPin.Fill = _useLightText ? Brush("#CBD5E1") : Brush("#334155");
        }
        DesktopBackdropService.Shared.RequestNoteRegionRefresh();
    }

    // =========================================================================
    // Silent Idle <-> Hover Chrome Fade + Window Geometry / Magnetic Snap
    // =========================================================================
    private void OnWindowPointerEntered(object? sender, PointerEventArgs e)
    {
        _isPointerInside = true;
        _idleFadeTimer.Stop();
        // Silently ensure full-screen backdrop is fresh before user even starts dragging!
        DesktopBackdropService.Shared.RequestFullScreenRefresh();
        UpdateChromeVisibility();
    }

    private void OnWindowPointerExited(object? sender, PointerEventArgs e)
    {
        _isPointerInside = false;
        _idleFadeTimer.Stop();
        _idleFadeTimer.Start();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        PalettePopover.IsVisible = false;
        if (!_isPointerInside)
            UpdateChromeVisibility();
    }

    private bool IsChromeShown() =>
        _isPointerInside || PalettePopover.IsVisible || IsActive || _resizeDir is not null;

    private void UpdateChromeVisibility()
    {
        if (_isManageMode)
            return;

        bool show = IsChromeShown();
        if (show)
        {
            _toolbarHideTimer.Stop();
            if (!BottomToolbarPill.IsVisible)
            {
                BottomToolbarPill.Opacity = 0.0;
                BottomToolbarPill.IsVisible = true;
                BottomToolbarPill.InvalidateVisual();
            }
            TopChromeBar.Opacity = 1.0;
            BottomToolbarPill.Opacity = 1.0;
            TopChromeBar.IsHitTestVisible = true;
            BottomToolbarPill.IsHitTestVisible = true;

            // Smooth breathing expansion: make room for top 6 buttons & bottom glass pill
            ContentScroll.Margin = new Thickness(0, 42, 3, 58);
            DragHandlePill.Margin = new Thickness(0, 21.25, 0, 0);
            DragHandlePill.Opacity = _useLightText ? 0.36 : 0.28;
        }
        else
        {
            TopChromeBar.Opacity = 0.0;
            BottomToolbarPill.Opacity = 0.0;
            TopChromeBar.IsHitTestVisible = false;
            BottomToolbarPill.IsHitTestVisible = false;
            _toolbarHideTimer.Stop();
            _toolbarHideTimer.Start();

            // Option A silent-idle breathing layout: glide content up to symmetric 22 DIP top margin + subtle top drag pill!
            ContentScroll.Margin = new Thickness(0, 16, 3, 18);
            DragHandlePill.Margin = new Thickness(0, 8, 0, 0);
            DragHandlePill.Opacity = _useLightText ? 0.24 : 0.20;
        }

        UpdateDragHandleVisibility();
    }

    private void ApplyGeometryFromModel()
    {
        _isApplyingGeometry = true;
        try
        {
            if (_note.X != int.MinValue && _note.Y != int.MinValue)
                Position = new PixelPoint(_note.X, _note.Y);

            double w = Math.Clamp(_note.Width, MinNoteWidth, MaxNoteWidth);
            double h = Math.Clamp(_note.Height, MinNoteHeight, MaxNoteHeight);
            _note.Width = w;
            _note.Height = h;

            if (_note.IsCollapsed)
            {
                Width = CollapsedPillWidth + OuterMargin * 2;
                Height = CollapsedPillHeight + OuterMargin * 2;
            }
            else
            {
                Width = w + OuterMargin * 2;
                Height = h + OuterMargin * 2;
            }
            UpdateDragHandleVisibility();
        }
        finally
        {
            _isApplyingGeometry = false;
        }
    }

    public void SyncWindowGeometryToModel()
    {
        _note.X = Position.X;
        _note.Y = Position.Y;
        if (!_note.IsCollapsed)
        {
            _note.Width = Math.Max(MinNoteWidth, Width - OuterMargin * 2);
            _note.Height = Math.Max(MinNoteHeight, Height - OuterMargin * 2);
        }
    }

    private void SnapToScreenEdgesIfClose()
    {
        var v = Win32Interop.GetVirtualScreenRect();
        double scale = RenderScaling > 0 ? RenderScaling : 1.0;
        int padPx = (int)Math.Round(OuterMargin * scale);
        int winW = (int)Math.Round(Width * scale);
        int winH = (int)Math.Round(Height * scale);

        int x = Position.X;
        int y = Position.Y;
        int visibleLeft = x + padPx;
        int visibleTop = y + padPx;
        int visibleRight = x + winW - padPx;
        int visibleBottom = y + winH - padPx;

        bool snapped = false;
        if (Math.Abs(visibleLeft - v.Left) <= MagneticSnapPx) { x = v.Left - padPx + 8; snapped = true; }
        else if (Math.Abs(visibleRight - v.Right) <= MagneticSnapPx) { x = v.Right - winW + padPx - 8; snapped = true; }

        if (Math.Abs(visibleTop - v.Top) <= MagneticSnapPx) { y = v.Top - padPx + 8; snapped = true; }
        else if (Math.Abs(visibleBottom - v.Bottom) <= MagneticSnapPx) { y = v.Bottom - winH + padPx - 8; snapped = true; }

        if (snapped)
        {
            _isApplyingGeometry = true;
            Position = new PixelPoint(x, y);
            _isApplyingGeometry = false;
        }
    }

    private void ApplyCollapseState(bool initial)
    {
        _isApplyingGeometry = true;
        try
        {
            if (_note.IsCollapsed)
            {
                if (!initial)
                {
                    _note.Width = Math.Max(MinNoteWidth, Width - OuterMargin * 2);
                    _note.Height = Math.Max(MinNoteHeight, Height - OuterMargin * 2);
                }
                if (_isManageMode)
                    SetManageMode(false);
                PalettePopover.IsVisible = false;
                ExpandedRoot.IsVisible = false;
                CollapsedRoot.IsVisible = true;
                Width = CollapsedPillWidth + OuterMargin * 2;
                Height = CollapsedPillHeight + OuterMargin * 2;
                UpdateCollapsedSummary();
            }
            else
            {
                CollapsedRoot.IsVisible = false;
                ExpandedRoot.IsVisible = true;
                Width = Math.Max(MinNoteWidth, _note.Width) + OuterMargin * 2;
                Height = Math.Max(MinNoteHeight, _note.Height) + OuterMargin * 2;
                UpdateDragHandleVisibility();
            }
        }
        finally
        {
            _isApplyingGeometry = false;
        }
        UpdateTrackedBackdropBounds();
        DesktopBackdropService.Shared.NotifyNoteRepositioned();
        InvalidateGlassVisuals();
    }

    private void UpdateCollapsedSummary()
    {
        CollapsedTitleText.Text = _note.DisplayTitle;
        int pending = _note.PendingTodoCount;
        CollapsedBadge.IsVisible = pending > 0;
        if (pending > 0)
            CollapsedBadgeText.Text = $"{pending} 待办";
    }

    // =========================================================================
    // VSync-Locked Direct Drag, Double-Click Collapse, and 8-Way Frameless Resize
    // =========================================================================
    private void OnDragHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Button) return;

        var now = DateTime.UtcNow;
        if ((now - _lastHeaderClickUtc).TotalMilliseconds < 320)
        {
            _lastHeaderClickUtc = DateTime.MinValue;
            ToggleCollapse();
            return;
        }
        _lastHeaderClickUtc = now;
        BeginDirectDrag(sender as Control, e);
    }

    private void OnCollapsedPillPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Button) return;

        var now = DateTime.UtcNow;
        if ((now - _lastHeaderClickUtc).TotalMilliseconds < 320)
        {
            _lastHeaderClickUtc = DateTime.MinValue;
            ToggleCollapse();
            return;
        }
        _lastHeaderClickUtc = now;
        BeginDirectDrag(sender as Control, e);
    }

    private void BeginDirectDrag(Control? captureTarget, PointerPressedEventArgs e)
    {
        if (_isDragging) return;
        if (!Win32Interop.GetCursorPos(out _dragStartCursorPx))
            return;

        e.Handled = true;
        if (_dragHandoffTimer is { IsEnabled: true })
        {
            _dragHandoffTimer.Stop();
            DesktopBackdropService.Shared.SetInteractiveDrag(_cachedHwnd, false);
        }
        _retireProxyTimer?.Stop();
        _isDragging = true;
        _dragLayerDirty = false;
        _atomicDragActive = false;
        System.Threading.Interlocked.Exchange(ref _dragRenderInFlight, 0);
        _cachedHwnd = _cachedHwnd != IntPtr.Zero ? _cachedHwnd : (TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        _dragStartWinPos = Position;
        _lastDragRequestedPos = Position;
        _lastDragAppliedPos = Position;
        _snapSaveTimer.Stop();

        DesktopBackdropService.Shared.SetInteractiveDrag(_cachedHwnd, true);
        e.Pointer.Capture(captureTarget ?? this);
        ScheduleDragFrame();
    }

    private void OnDragHeaderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging) return;
        e.Handled = true;
        ScheduleDragFrame();
    }

    private void OnDragHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging) return;
        e.Handled = true;
        EndDirectDrag(e.Pointer);
    }

    private void OnDragHeaderPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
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

        // Backpressure guard: wait for the in-flight GPU frame to finish its atomic DirectComposition
        // commit before issuing the next frame (80ms safety timeout so drag never stalls or breaks lockstep).
        if (System.Threading.Volatile.Read(ref _dragRenderInFlight) != 0)
        {
            if (DragClock.ElapsedMilliseconds - _dragRenderIssuedMs < 80)
            {
                ScheduleDragFrame();
                return;
            }
            System.Threading.Interlocked.Exchange(ref _dragRenderInFlight, 0);
        }

        if (Win32Interop.GetCursorPos(out var cur))
        {
            int targetX = _dragStartWinPos.X + (cur.X - _dragStartCursorPx.X);
            int targetY = _dragStartWinPos.Y + (cur.Y - _dragStartCursorPx.Y);
            RenderDragFrame(new PixelPoint(targetX, targetY));
        }

        // Keep locked to display VSync while pointer button stays held
        if (_isDragging)
            ScheduleDragFrame();
    }

    private void RenderDragFrame(PixelPoint targetPos)
    {
        if (targetPos != _lastDragRequestedPos || _dragLayerDirty)
        {
            _dragLayerDirty = false;
            if (!_atomicDragActive)
            {
                if (_dragProxy is null)
                {
                    _dragProxy = new AtomicDragProxy();
                    DesktopBackdropService.Shared.RegisterExcludedWindow(_dragProxy.Handle);
                }
                _dragProxy.PrepareShow(_note.IsPinned);
                _atomicDragActive = true;
            }

            _lastDragRequestedPos = targetPos;
            double scale = RenderScaling > 0 ? RenderScaling : 1.0;
            int padPx = (int)Math.Round(OuterMargin * scale);
            var origin = new PixelPoint(targetPos.X + padPx, targetPos.Y + padPx);
            long seq = ++_dragFrameSeq;

            var activeBackdrop = _note.IsCollapsed ? CollapsedBackdrop : LiveBackdrop;
            activeBackdrop.OverrideFrameSeq = seq;
            activeBackdrop.OverrideScreenOrigin = origin;

            DragCopyOverlay.SetAtomicDrag(_dragProxy!, activeBackdrop, seq, origin, targetPos, OnAtomicDragFrameCommitted);

            System.Threading.Interlocked.Exchange(ref _dragRenderInFlight, 1);
            _dragRenderIssuedMs = DragClock.ElapsedMilliseconds;
            WindowRootGrid.InvalidateVisual();
            InvalidateGlassVisuals();
            DragCopyOverlay.InvalidateVisual();
        }
    }

    private void OnAtomicDragFrameCommitted()
    {
        System.Threading.Interlocked.Exchange(ref _dragRenderInFlight, 0);
    }

    private void ApplyDraggedWindowPosition(PixelPoint targetPos)
    {
        if (targetPos == _lastDragAppliedPos) return;
        _lastDragAppliedPos = targetPos;
        if (_cachedHwnd != IntPtr.Zero)
            Win32Interop.MoveWindowFast(_cachedHwnd, targetPos.X, targetPos.Y);
        else
            Position = targetPos;
    }

    private void EndDirectDrag(IPointer? pointer)
    {
        if (!_isDragging) return;
        _isDragging = false;
        _dragFrameScheduled = false;
        System.Threading.Interlocked.Exchange(ref _dragRenderInFlight, 0);
        pointer?.Capture(null);

        LiveBackdrop.OverrideFrameSeq = 0;
        CollapsedBackdrop.OverrideFrameSeq = 0;
        LiveBackdrop.OverrideScreenOrigin = null;
        CollapsedBackdrop.OverrideScreenOrigin = null;

        if (!_atomicDragActive)
        {
            DragCopyOverlay.SetOff();
            DesktopBackdropService.Shared.SetInteractiveDrag(_cachedHwnd, false);
            return;
        }

        // Move stationary (currently transparent!) NoteWindow ONCE to final target position
        ApplyDraggedWindowPosition(_lastDragRequestedPos);

        _isApplyingGeometry = true;
        try { Position = _lastDragAppliedPos; }
        finally { _isApplyingGeometry = false; }

        SnapToScreenEdgesIfClose();
        UpdateTrackedBackdropBounds();
        SyncWindowGeometryToModel();
        _coordinator.Storage.ScheduleSave(notifyUi: false);

        // Render 1 normal visible frame on NoteWindow; hide the atomic proxy cleanly after DWM latches (25ms)
        DragCopyOverlay.SetHandoffOnce(() =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_isDragging) return;
                _dragHandoffTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                _dragHandoffTimer.Tick -= OnDragHandoffTick;
                _dragHandoffTimer.Tick += OnDragHandoffTick;
                _dragHandoffTimer.Stop();
                _dragHandoffTimer.Start();
            }, DispatcherPriority.Send);
        });

        WindowRootGrid.InvalidateVisual();
        InvalidateGlassVisuals();
        DragCopyOverlay.InvalidateVisual();
    }

    private void ReleaseDragProxy()
    {
        if (_dragProxy is null) return;
        DesktopBackdropService.Shared.UnregisterExcludedWindow(_dragProxy.Handle);
        _dragProxy.Dispose();
        _dragProxy = null;
    }

    private void OnDragHandoffTick(object? sender, EventArgs e)
    {
        _dragHandoffTimer?.Stop();
        if (_isDragging) return;
        _dragProxy?.Hide();
        if (_dragProxy != null)
        {
            // Retire the hidden DComp window on its creating UI thread.
            if (_retireProxyTimer == null)
            {
                _retireProxyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
                _retireProxyTimer.Tick += (_, _) =>
                {
                    _retireProxyTimer.Stop();
                    if (_isDragging || _atomicDragActive) return;
                    ReleaseDragProxy();
                };
            }
            _retireProxyTimer.Start();
        }
        _atomicDragActive = false;
        DragCopyOverlay.SetOff();
        DesktopBackdropService.Shared.NotifyNoteRepositioned();
        DesktopBackdropService.Shared.SetInteractiveDrag(_cachedHwnd, false);
        EvaluateAdaptiveContrast(force: false);
    }

    private void OnResizeEdgePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (sender is not Control { Tag: string dir } edgeCtrl) return;
        if (!Win32Interop.GetCursorPos(out _resizeStartCursorPx)) return;

        e.Handled = true;
        _resizeDir = dir;
        _resizeStartWinPos = Position;
        _resizeStartW = Width;
        _resizeStartH = Height;
        DesktopBackdropService.Shared.SetInteractiveDrag(_cachedHwnd, true);
        e.Pointer.Capture(edgeCtrl);
        UpdateChromeVisibility();
    }

    private void OnResizeEdgeMoved(object? sender, PointerEventArgs e)
    {
        if (_resizeDir is null) return;
        e.Handled = true;
        if (!_resizeFrameScheduled)
        {
            _resizeFrameScheduled = true;
            RequestAnimationFrame(OnResizeAnimationFrame);
        }
    }

    private void OnResizeAnimationFrame(TimeSpan _)
    {
        _resizeFrameScheduled = false;
        if (_resizeDir is null) return;
        if (!Win32Interop.GetCursorPos(out var curMousePx)) return;

        double scale = RenderScaling > 0 ? RenderScaling : 1.0;
        double dxDip = (curMousePx.X - _resizeStartCursorPx.X) / scale;
        double dyDip = (curMousePx.Y - _resizeStartCursorPx.Y) / scale;

        double minWinW = MinNoteWidth + OuterMargin * 2;
        double maxWinW = MaxNoteWidth + OuterMargin * 2;
        double minWinH = MinNoteHeight + OuterMargin * 2;
        double maxWinH = MaxNoteHeight + OuterMargin * 2;

        double newW = _resizeStartW;
        double newH = _resizeStartH;
        int newX = _resizeStartWinPos.X;
        int newY = _resizeStartWinPos.Y;

        if (_resizeDir.Contains('E'))
        {
            newW = Math.Clamp(_resizeStartW + dxDip, minWinW, maxWinW);
        }
        else if (_resizeDir.Contains('W'))
        {
            newW = Math.Clamp(_resizeStartW - dxDip, minWinW, maxWinW);
            double actualDeltaW = newW - _resizeStartW;
            newX = _resizeStartWinPos.X - (int)Math.Round(actualDeltaW * scale);
        }

        if (_resizeDir.Contains('S'))
        {
            newH = Math.Clamp(_resizeStartH + dyDip, minWinH, maxWinH);
        }
        else if (_resizeDir.Contains('N'))
        {
            newH = Math.Clamp(_resizeStartH - dyDip, minWinH, maxWinH);
            double actualDeltaH = newH - _resizeStartH;
            newY = _resizeStartWinPos.Y - (int)Math.Round(actualDeltaH * scale);
        }

        int padPx = (int)Math.Round(OuterMargin * scale);
        LiveBackdrop.OverrideScreenOrigin = new PixelPoint(newX + padPx, newY + padPx);

        _isApplyingGeometry = true;
        try
        {
            if (newX != Position.X || newY != Position.Y)
                Position = new PixelPoint(newX, newY);
            Width = newW;
            Height = newH;
        }
        finally
        {
            _isApplyingGeometry = false;
        }

        InvalidateGlassVisuals();
    }

    private void OnResizeEdgeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_resizeDir is null) return;
        e.Handled = true;
        FinishResize(e.Pointer);
    }

    private void OnResizeCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_resizeDir is null) return;
        FinishResize(null);
    }

    private void FinishResize(IPointer? pointer)
    {
        if (_resizeDir is null) return;
        _resizeDir = null;
        _resizeFrameScheduled = false;
        pointer?.Capture(null);
        LiveBackdrop.OverrideScreenOrigin = null;
        UpdateTrackedBackdropBounds();
        DesktopBackdropService.Shared.NotifyNoteRepositioned();
        DesktopBackdropService.Shared.SetInteractiveDrag(_cachedHwnd, false);
        SyncWindowGeometryToModel();
        _coordinator.Storage.ScheduleSave(notifyUi: false);
        EvaluateAdaptiveContrast(force: false);
        InvalidateGlassVisuals();
        UpdateChromeVisibility();
    }

    // =========================================================================
    // Top Chrome & Palette Actions
    // =========================================================================
    private void BuildPaletteSwatches()
    {
        PaletteSwatchesHost.Children.Clear();
        foreach (var style in AllStyles)
        {
            var bead = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(2.5),
                Cursor = new Cursor(StandardCursorType.Hand),
                Tag = style,
                Child = new Ellipse { Fill = new SolidColorBrush(GlassStyleMetadata.GetSwatchColor(style)) }
            };
            ToolTip.SetTip(bead, GlassStyleMetadata.GetDisplayName(style));
            bead.PointerPressed += (_, ev) =>
            {
                if (!ev.GetCurrentPoint(bead).Properties.IsLeftButtonPressed) return;
                ev.Handled = true;
                _note.Style = style;
                _note.UpdatedAt = DateTime.Now;
                ApplyGlassPreset(forceRebuild: false);
                PalettePopover.IsVisible = false;
                _coordinator.Storage.ScheduleSave();
            };
            PaletteSwatchesHost.Children.Add(bead);
        }
        UpdatePaletteSwatchSelection();
    }

    private void UpdatePaletteSwatchSelection()
    {
        foreach (var child in PaletteSwatchesHost.Children)
        {
            if (child is Border b && b.Tag is GlassStyleKind kind)
            {
                bool selected = kind == _note.Style;
                b.BorderBrush = selected ? Brushes.White : Brush("#44FFFFFF");
                b.BorderThickness = new Thickness(selected ? 2 : 1);
            }
        }
    }

    private void OnNewNoteClick(object? sender, RoutedEventArgs e) =>
        _coordinator.CreateAndOpenNote(_note.Style, nearWindow: this);

    private void OnOpenDrawerClick(object? sender, RoutedEventArgs e) =>
        SetManageMode(true);

    public void ToggleManageMode() => SetManageMode(!_isManageMode);

    public void SetManageMode(bool active)
    {
        if (active && _note.IsCollapsed)
            ToggleCollapse();

        if (_isManageMode == active)
        {
            if (active) RefreshManageNotesList();
            return;
        }

        _isManageMode = active;
        if (active)
        {
            PalettePopover.IsVisible = false;
            _toolbarHideTimer.Stop();
            ManageSearchBox.Text = string.Empty;
            ApplyManageModePalette();
            RefreshManageNotesList();

            EditorViewLayer.Opacity = 0;
            EditorViewLayer.IsVisible = false;
            ManageViewLayer.IsVisible = true;
            ManageViewLayer.Opacity = 1;
        }
        else
        {
            ManageViewLayer.Opacity = 0;
            ManageViewLayer.IsVisible = false;
            EditorViewLayer.IsVisible = true;
            EditorViewLayer.Opacity = 1;
        }

        UpdateChromeVisibility();
        InvalidateGlassVisuals();
    }

    private void OnCoordinatorDataChanged()
    {
        if (!_isManageMode) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_isManageMode)
                RefreshManageNotesList();
        });
    }

    private void ApplyManageModePalette()
    {
        bool dark = _useLightText;
        ManageThemeScope.RequestedThemeVariant = dark
            ? Avalonia.Styling.ThemeVariant.Dark
            : Avalonia.Styling.ThemeVariant.Light;

        // Subtle frosted veil preserves live Liquid Glass refraction while keeping all text crisp
        ManageViewLayer.Background = Brush(dark ? "#5C0E131D" : "#78F8FAFC");
        BtnManageBack.Background = Brush(dark ? "#24FFFFFF" : "#1C0F172A");
        IconManageBack.Stroke = Brush(dark ? "#E2E8F0" : "#1E293B");
        ManageTitleText.Foreground = Brush(dark ? "#F8FAFC" : "#0F172A");
        ManageVersionText.Foreground = Brush(dark ? "#CBD5E1" : "#475569");

        ManageSearchBoxBorder.Background = Brush(dark ? "#22FFFFFF" : "#160F172A");
        ManageSearchBoxBorder.BorderBrush = Brush(dark ? "#36FFFFFF" : "#280F172A");
        IconManageSearch.Stroke = Brush(dark ? "#CBD5E1" : "#475569");
        ManageSearchBox.Foreground = Brush(dark ? "#F8FAFC" : "#0F172A");
        ManageSearchBox.PlaceholderForeground = Brush(dark ? "#B8CBD5E1" : "#99475569");
        ManageSearchBox.CaretBrush = Brush(dark ? "#38BDF8" : "#0284C7");

        ManageFooterBorder.Background = Brush(dark ? "#1EFFFFFF" : "#140F172A");
        ManageFooterBorder.BorderBrush = Brush(dark ? "#2CFFFFFF" : "#220F172A");
        ManageChkAutoStart.Foreground = Brush(dark ? "#E2E8F0" : "#1E293B");
        BtnManageDataFolder.Foreground = Brush(dark ? "#E2E8F0" : "#1E293B");
        BtnManageDataFolder.Background = Brush(dark ? "#22FFFFFF" : "#180F172A");
        BtnManageExit.Foreground = Brush(dark ? "#FCA5A5" : "#DC2626");
        BtnManageExit.Background = Brush(dark ? "#28EF4444" : "#20EF4444");

        if (_isManageMode)
            RefreshManageNotesList();
    }

    public void RefreshManageNotesList()
    {
        _suppressManageCheckEvent = true;
        ManageChkAutoStart.IsChecked = _coordinator.Storage.Database.Settings.AutoStart;
        _suppressManageCheckEvent = false;

        var ver = typeof(NoteWindow).Assembly.GetName().Version;
        ManageVersionText.Text = ver is not null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v1.1.0";

        string query = ManageSearchBox.Text?.Trim() ?? string.Empty;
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

        ManageNotesListHost.Children.Clear();

        if (notes.Count == 0)
        {
            ManageNotesListHost.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(query) ? "还没有便签，点右上角 + 新建一张吧" : $"没有找到包含「{query}」的便签",
                FontFamily = UiFont,
                FontSize = 12.5,
                Foreground = Brush(_useLightText ? "#94A3B8" : "#64748B"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 40, 0, 0)
            });
            return;
        }

        foreach (var note in notes)
        {
            ManageNotesListHost.Children.Add(BuildManageNoteCard(note));
        }
    }

    private Control BuildManageNoteCard(NoteDocument note)
    {
        bool dark = _useLightText;
        bool isCurrent = note.Id == _note.Id;
        var swatch = GlassStyleMetadata.GetSwatchColor(note.Style);

        var cardBg = dark
            ? (isCurrent ? "#2C38BDF8" : (note.IsOpen ? "#20FFFFFF" : "#12FFFFFF"))
            : (isCurrent ? "#240A84FF" : (note.IsOpen ? "#180F172A" : "#0D0F172A"));
        var cardBorder = dark
            ? (isCurrent ? "#6638BDF8" : (note.IsOpen ? "#34FFFFFF" : "#1CFFFFFF"))
            : (isCurrent ? "#550A84FF" : (note.IsOpen ? "#260F172A" : "#160F172A"));

        var card = new Border
        {
            Background = Brush(cardBg),
            BorderBrush = Brush(cardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(11, 9),
            Cursor = new Cursor(StandardCursorType.Hand)
        };

        var grid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto")
        };

        var dot = new Ellipse
        {
            Width = 9.5,
            Height = 9.5,
            Fill = new SolidColorBrush(swatch),
            Stroke = Brush(dark ? "#66FFFFFF" : "#440F172A"),
            StrokeThickness = 0.8,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 9, 0)
        };
        grid.Children.Add(dot);

        var textStack = new StackPanel { Spacing = 2.5 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        titleRow.Children.Add(new TextBlock
        {
            Text = note.DisplayTitle,
            FontFamily = UiFont,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(dark ? "#F8FAFC" : "#0F172A"),
            MaxWidth = 170,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        if (isCurrent)
        {
            titleRow.Children.Add(new Border
            {
                Background = Brush(dark ? "#3638BDF8" : "#240284C7"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "当前",
                    FontFamily = UiFont,
                    FontSize = 9.5,
                    Foreground = Brush(dark ? "#BAE6FD" : "#0369A1")
                }
            });
        }
        else if (note.IsPinned)
        {
            titleRow.Children.Add(new Border
            {
                Background = Brush(dark ? "#2E38BDF8" : "#1F0284C7"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "置顶",
                    FontFamily = UiFont,
                    FontSize = 9.5,
                    Foreground = Brush(dark ? "#7DD3FC" : "#0369A1")
                }
            });
        }

        textStack.Children.Add(titleRow);
        textStack.Children.Add(new TextBlock
        {
            Text = note.DisplaySnippet,
            FontFamily = UiFont,
            FontSize = 11.2,
            Foreground = Brush(dark ? "#94A3B8" : "#475569"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        var rightStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 5,
            Margin = new Thickness(6, 0, 0, 0)
        };
        rightStack.Children.Add(new TextBlock
        {
            Text = note.RelativeTimeLabel,
            FontFamily = UiFont,
            FontSize = 10.5,
            Foreground = Brush(dark ? "#94A3B8" : "#64748B"),
            HorizontalAlignment = HorizontalAlignment.Right
        });

        var delBtn = new Button
        {
            Content = "删除",
            FontFamily = UiFont,
            FontSize = 10.2,
            Foreground = Brush(dark ? "#FCA5A5" : "#DC2626"),
            Background = Brush(dark ? "#22EF4444" : "#1AEF4444"),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(7, 2),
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
            if (!ev.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            if (isCurrent)
            {
                SetManageMode(false);
            }
            else
            {
                SetManageMode(false);
                _coordinator.OpenNoteWindow(note, activate: true);
            }
        };

        return card;
    }

    private void OnExitManageModeClick(object? sender, RoutedEventArgs e) => SetManageMode(false);

    private void OnManageNewNoteClick(object? sender, RoutedEventArgs e)
    {
        SetManageMode(false);
        _coordinator.CreateAndOpenNote(_note.Style, nearWindow: this);
    }

    private void OnManageSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (_isManageMode)
            RefreshManageNotesList();
    }

    private void OnManageAutoStartChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressManageCheckEvent) return;
        _coordinator.SetAutoStart(ManageChkAutoStart.IsChecked == true);
    }

    private void OnManageOpenFolderClick(object? sender, RoutedEventArgs e) =>
        _coordinator.OpenDataFolder();

    private void OnManageExitAppClick(object? sender, RoutedEventArgs e) =>
        _coordinator.Shutdown();

    private void OnTogglePinClick(object? sender, RoutedEventArgs e)
    {
        _note.IsPinned = !_note.IsPinned;
        ApplyPinState();
        _coordinator.Storage.ScheduleSave();
    }

    private void OnTogglePaletteClick(object? sender, RoutedEventArgs e)
    {
        PalettePopover.IsVisible = !PalettePopover.IsVisible;
        UpdateChromeVisibility();
    }

    private void OnToggleCollapseClick(object? sender, RoutedEventArgs e) => ToggleCollapse();

    private void ToggleCollapse()
    {
        _note.IsCollapsed = !_note.IsCollapsed;
        ApplyCollapseState(initial: false);
        _coordinator.Storage.ScheduleSave(notifyUi: false);
    }

    private void OnCloseNoteClick(object? sender, RoutedEventArgs e) => Close();

    // =========================================================================
    // Smart Block Editor (Notion x Apple Notes Fluidity)
    // =========================================================================
    private void RebuildBlocksVisualTree(string? focusBlockId = null, int? focusCaret = null)
    {
        _isRebuildingBlocks = true;
        try
        {
            if (_note.Blocks.Count == 0)
                _note.Blocks.Add(new NoteBlock { Kind = NoteBlockKind.Paragraph });

            BlocksHost.Children.Clear();
            _blockTextBoxes.Clear();

            for (int i = 0; i < _note.Blocks.Count; i++)
            {
                var block = _note.Blocks[i];
                var row = block.Kind == NoteBlockKind.Image
                    ? BuildImageBlockVisual(block)
                    : BuildTextBlockVisual(block, isFirst: i == 0);
                row.Tag = block;
                BlocksHost.Children.Add(row);
            }

            if (_focusedBlock is null || !_note.Blocks.Contains(_focusedBlock))
                _focusedBlock = _note.Blocks.FirstOrDefault(b => b.Kind != NoteBlockKind.Image);

            UpdateToolbarButtonVisuals();
            UpdateCollapsedSummary();
        }
        finally
        {
            _isRebuildingBlocks = false;
        }

        if (focusBlockId is not null && _blockTextBoxes.TryGetValue(focusBlockId, out var targetTb))
        {
            Dispatcher.UIThread.Post(() =>
            {
                targetTb.Focus();
                int len = targetTb.Text?.Length ?? 0;
                targetTb.CaretIndex = focusCaret.HasValue ? Math.Clamp(focusCaret.Value, 0, len) : len;
            }, DispatcherPriority.Input);
        }
    }

    private Control BuildTextBlockVisual(NoteBlock block, bool isFirst)
    {
        var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*") };

        // Optional leading adornment (Checkbox / Bullet dot) aligned strictly to first-line optical center (y = 11.0 DIP)
        if (block.Kind == NoteBlockKind.Todo)
        {
            var checkBtn = new Border
            {
                Name = "TodoBox",
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2.5, 9, 0),
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            checkBtn.PointerPressed += (_, ev) =>
            {
                if (!ev.GetCurrentPoint(checkBtn).Properties.IsLeftButtonPressed) return;
                ev.Handled = true;
                block.IsChecked = !block.IsChecked;
                _note.UpdatedAt = DateTime.Now;
                ApplyBlockColors(grid, block);
                UpdateCollapsedSummary();
                _coordinator.Storage.ScheduleSave();
            };
            grid.Children.Add(checkBtn);
        }
        else if (block.Kind == NoteBlockKind.Bullet)
        {
            var bullet = new Ellipse
            {
                Name = "BulletDot",
                Width = 5,
                Height = 5,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(5.5, 8.0, 10, 0)
            };
            grid.Children.Add(bullet);
        }

        var tb = new TextBox
        {
            Text = block.Text,
            PlaceholderText = isFirst && block.Kind == NoteBlockKind.Heading ? "标题…" : (isFirst ? "随手记点什么…" : string.Empty)
        };
        tb.Classes.Add("noteBlock");

        if (block.Kind == NoteBlockKind.Code)
        {
            var codeWrap = new Border
            {
                Name = "CodeWrap",
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 5),
                Margin = new Thickness(0, 2)
            };
            tb.FontFamily = MonoFont;
            tb.FontSize = 12.5;
            codeWrap.Child = tb;
            Grid.SetColumn(codeWrap, 1);
            grid.Children.Add(codeWrap);
        }
        else
        {
            tb.FontFamily = UiFont;
            tb.FontSize = block.Kind == NoteBlockKind.Heading ? 16.5 : 13.8;
            tb.LineHeight = block.Kind == NoteBlockKind.Heading ? 24.0 : 21.0;
            Grid.SetColumn(tb, 1);
            grid.Children.Add(tb);
        }

        ApplyTextStyle(tb, block);
        ApplyBlockColors(grid, block);

        tb.GotFocus += (_, _) =>
        {
            _focusedBlock = block;
            PalettePopover.IsVisible = false;
            UpdateChromeVisibility();
            UpdateToolbarButtonVisuals();
        };

        tb.TextChanged += (_, _) =>
        {
            if (_isRebuildingBlocks) return;
            string txt = tb.Text ?? string.Empty;

            // Instant Markdown auto-conversion shortcuts at line start
            if (block.Kind == NoteBlockKind.Paragraph)
            {
                if (txt.StartsWith("[] ") || txt.StartsWith("[ ] "))
                {
                    block.Kind = NoteBlockKind.Todo;
                    block.Text = txt.StartsWith("[] ") ? txt[3..] : txt[4..];
                    _note.UpdatedAt = DateTime.Now;
                    _coordinator.Storage.ScheduleSave();
                    RebuildBlocksVisualTree(block.Id, 0);
                    return;
                }
                if (txt.StartsWith("- ") || txt.StartsWith("* "))
                {
                    block.Kind = NoteBlockKind.Bullet;
                    block.Text = txt[2..];
                    _note.UpdatedAt = DateTime.Now;
                    _coordinator.Storage.ScheduleSave();
                    RebuildBlocksVisualTree(block.Id, 0);
                    return;
                }
                if (txt.StartsWith("# "))
                {
                    block.Kind = NoteBlockKind.Heading;
                    block.IsBold = true;
                    block.Text = txt[2..];
                    _note.UpdatedAt = DateTime.Now;
                    _coordinator.Storage.ScheduleSave();
                    RebuildBlocksVisualTree(block.Id, 0);
                    return;
                }
                if (txt == "```")
                {
                    block.Kind = NoteBlockKind.Code;
                    block.Text = string.Empty;
                    _note.UpdatedAt = DateTime.Now;
                    _coordinator.Storage.ScheduleSave();
                    RebuildBlocksVisualTree(block.Id, 0);
                    return;
                }
            }

            block.Text = txt;
            _note.UpdatedAt = DateTime.Now;
            UpdateCollapsedSummary();
            _coordinator.Storage.ScheduleSave();
        };

        tb.AddHandler(KeyDownEvent, (_, e) => HandleBlockKeyDown(block, tb, e), RoutingStrategies.Tunnel);

        _blockTextBoxes[block.Id] = tb;
        return grid;
    }

    private Control BuildImageBlockVisual(NoteBlock block)
    {
        var outer = new Border
        {
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            Margin = new Thickness(0, 4),
            Background = Brush("#440B1120"),
            BorderBrush = Brush("#33FFFFFF"),
            BorderThickness = new Thickness(1)
        };

        var grid = new Grid();
        Bitmap? bmp = GetOrLoadImage(block.ImageFileName);

        if (bmp is not null)
        {
            var img = new Image
            {
                Source = bmp,
                Stretch = Stretch.Uniform,
                MaxHeight = 230,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            img.PointerPressed += (_, ev) =>
            {
                if (ev.GetCurrentPoint(img).Properties.IsLeftButtonPressed)
                {
                    var viewer = new ImageLightboxWindow(bmp);
                    viewer.Show();
                }
            };
            grid.Children.Add(img);
        }
        else
        {
            grid.Children.Add(new TextBlock
            {
                Text = "图片文件已丢失",
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = Brush("#94A3B8"),
                Margin = new Thickness(16),
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }

        var delBtn = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            Background = Brush("#AA0F172A"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8),
            Cursor = new Cursor(StandardCursorType.Hand),
            Opacity = 0.0,
            Content = new Viewbox
            {
                Width = 10,
                Height = 10,
                Child = new Avalonia.Controls.Shapes.Path
                {
                    Width = 24,
                    Height = 24,
                    Data = Avalonia.Media.Geometry.Parse("M6 6l12 12M18 6l-12 12"),
                    Stroke = Brushes.White,
                    StrokeThickness = 2.4,
                    StrokeLineCap = PenLineCap.Round
                }
            }
        };
        delBtn.Click += (_, _) =>
        {
            _note.Blocks.Remove(block);
            _note.UpdatedAt = DateTime.Now;
            _coordinator.Storage.ScheduleSave();
            RebuildBlocksVisualTree();
        };

        outer.PointerEntered += (_, _) => delBtn.Opacity = 1.0;
        outer.PointerExited += (_, _) => delBtn.Opacity = 0.0;

        grid.Children.Add(delBtn);
        outer.Child = grid;
        return outer;
    }

    private Bitmap? GetOrLoadImage(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;
        if (_imageCache.TryGetValue(fileName, out var cached)) return cached;

        string? fullPath = _coordinator.Storage.GetImageFullPath(fileName);
        if (fullPath is null) return null;

        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bmp = new Bitmap(fs);
            _imageCache[fileName] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void ApplyTextStyle(TextBox tb, NoteBlock block)
    {
        tb.FontWeight = (block.IsBold || block.Kind == NoteBlockKind.Heading) ? FontWeight.Bold : FontWeight.Normal;
        tb.FontStyle = block.IsItalic ? FontStyle.Italic : FontStyle.Normal;

        // TextBox in Avalonia 12 doesn't expose TextDecorations directly; simulate completed/strike via Opacity + custom hint
        if (block.IsChecked || block.IsStrikethrough)
            tb.Opacity = 0.56;
        else
            tb.Opacity = 1.0;
    }

    private void ApplyBlockColors(Control rowControl, NoteBlock block)
    {
        if (rowControl is not Grid grid) return;

        var primary = _useLightText ? Brush("#F8FAFC") : Brush("#0F172A");
        var secondary = _useLightText ? Brush("#E2E8F0") : Brush("#1E293B");
        var caret = _useLightText ? Brush("#38BDF8") : Brush("#0A84FF");

        foreach (var child in grid.Children)
        {
            if (child is Border b && b.Name == "TodoBox")
            {
                if (block.IsChecked)
                {
                    b.Background = Brush("#0A84FF");
                    b.BorderBrush = Brush("#0A84FF");
                    b.BorderThickness = new Thickness(0);
                    b.Child = new Viewbox
                    {
                        Width = 10,
                        Height = 10,
                        Child = new Avalonia.Controls.Shapes.Path
                        {
                            Width = 24,
                            Height = 24,
                            Data = Avalonia.Media.Geometry.Parse("M5 12.5l4.2 4.2L19 7"),
                            Stroke = Brushes.White,
                            StrokeThickness = 2.8,
                            StrokeLineCap = PenLineCap.Round,
                            StrokeJoin = PenLineJoin.Round
                        }
                    };
                }
                else
                {
                    b.Background = _useLightText ? Brush("#18FFFFFF") : Brush("#22FFFFFF");
                    b.BorderBrush = _useLightText ? Brush("#88CBD5E1") : Brush("#88334155");
                    b.BorderThickness = new Thickness(1.5);
                    b.Child = null;
                }
            }
            else if (child is Ellipse dot && dot.Name == "BulletDot")
            {
                dot.Fill = _useLightText ? Brush("#94A3B8") : Brush("#475569");
            }
            else if (child is Border codeWrap && codeWrap.Name == "CodeWrap")
            {
                codeWrap.Background = _useLightText ? Brush("#2438BDF8") : Brush("#1C0A84FF");
                codeWrap.BorderBrush = _useLightText ? Brush("#4438BDF8") : Brush("#330A84FF");
                codeWrap.BorderThickness = new Thickness(1);
                if (codeWrap.Child is TextBox ctb)
                {
                    ctb.Foreground = _useLightText ? Brush("#7DD3FC") : Brush("#0369A1");
                    ctb.CaretBrush = caret;
                    ApplyTextStyle(ctb, block);
                }
            }
            else if (child is TextBox tb)
            {
                tb.Foreground = block.Kind == NoteBlockKind.Heading ? primary : secondary;
                tb.CaretBrush = caret;
                ApplyTextStyle(tb, block);
            }
        }
    }

    private void HandleBlockKeyDown(NoteBlock block, TextBox tb, KeyEventArgs e)
    {
        int idx = _note.Blocks.IndexOf(block);
        if (idx < 0) return;

        // Smart Ctrl+V: paste screenshot image directly from clipboard if available!
        if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            byte[]? pngBytes = Win32Interop.TryGetClipboardImagePng();
            if (pngBytes is not null)
            {
                e.Handled = true;
                InsertImageBytesAfter(block, pngBytes);
                return;
            }
        }

        // Formatting shortcuts
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Key == Key.B) { e.Handled = true; ToggleBold(); return; }
            if (e.Key == Key.I) { e.Handled = true; ToggleItalic(); return; }
            if (e.Key == Key.U) { e.Handled = true; ToggleUnderline(); return; }
            if (e.Key == Key.X && e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { e.Handled = true; ToggleStrike(); return; }
            if (e.Key == Key.T && e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { e.Handled = true; ToggleBlockKind(NoteBlockKind.Todo); return; }
        }

        // Enter: create new block seamlessly (Shift+Enter inserts soft newline inside block)
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;

            // Empty Todo/Bullet/Heading/Code -> convert back to clean Paragraph
            if (string.IsNullOrEmpty(block.Text) && block.Kind != NoteBlockKind.Paragraph)
            {
                block.Kind = NoteBlockKind.Paragraph;
                block.IsBold = false;
                _note.UpdatedAt = DateTime.Now;
                _coordinator.Storage.ScheduleSave();
                RebuildBlocksVisualTree(block.Id, 0);
                return;
            }

            string text = tb.Text ?? string.Empty;
            int caret = Math.Clamp(tb.CaretIndex, 0, text.Length);
            string before = text[..caret];
            string after = text[caret..];

            block.Text = before;

            var nextKind = block.Kind switch
            {
                NoteBlockKind.Todo => NoteBlockKind.Todo,
                NoteBlockKind.Bullet => NoteBlockKind.Bullet,
                _ => NoteBlockKind.Paragraph
            };

            var nextBlock = new NoteBlock { Kind = nextKind, Text = after };
            _note.Blocks.Insert(idx + 1, nextBlock);
            _note.UpdatedAt = DateTime.Now;
            _coordinator.Storage.ScheduleSave();
            RebuildBlocksVisualTree(nextBlock.Id, 0);
            return;
        }

        // Backspace at index 0: demote special block or merge smoothly into previous text block
        if (e.Key == Key.Back && tb.CaretIndex == 0 && tb.SelectionStart == tb.SelectionEnd)
        {
            if (block.Kind != NoteBlockKind.Paragraph)
            {
                e.Handled = true;
                block.Kind = NoteBlockKind.Paragraph;
                if (block.IsBold) block.IsBold = false;
                _note.UpdatedAt = DateTime.Now;
                _coordinator.Storage.ScheduleSave();
                RebuildBlocksVisualTree(block.Id, 0);
                return;
            }

            if (idx > 0)
            {
                e.Handled = true;
                var prev = _note.Blocks[idx - 1];
                if (prev.Kind == NoteBlockKind.Image)
                {
                    if (string.IsNullOrEmpty(block.Text))
                        _note.Blocks.RemoveAt(idx);
                    else
                        _note.Blocks.RemoveAt(idx - 1);
                    _note.UpdatedAt = DateTime.Now;
                    _coordinator.Storage.ScheduleSave();
                    RebuildBlocksVisualTree();
                }
                else
                {
                    int mergeCaret = prev.Text.Length;
                    prev.Text += block.Text;
                    _note.Blocks.RemoveAt(idx);
                    _note.UpdatedAt = DateTime.Now;
                    _coordinator.Storage.ScheduleSave();
                    RebuildBlocksVisualTree(prev.Id, mergeCaret);
                }
                return;
            }
        }

        // Arrow Up / Down cross-block navigation
        if (e.Key == Key.Up && tb.CaretIndex == 0 && idx > 0)
        {
            for (int j = idx - 1; j >= 0; j--)
            {
                if (_blockTextBoxes.TryGetValue(_note.Blocks[j].Id, out var prevTb))
                {
                    e.Handled = true;
                    prevTb.Focus();
                    prevTb.CaretIndex = prevTb.Text?.Length ?? 0;
                    break;
                }
            }
        }
        else if (e.Key == Key.Down && tb.CaretIndex >= (tb.Text?.Length ?? 0) && idx < _note.Blocks.Count - 1)
        {
            for (int j = idx + 1; j < _note.Blocks.Count; j++)
            {
                if (_blockTextBoxes.TryGetValue(_note.Blocks[j].Id, out var nextTb))
                {
                    e.Handled = true;
                    nextTb.Focus();
                    nextTb.CaretIndex = 0;
                    break;
                }
            }
        }
    }

    private void OnGlobalPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (PalettePopover.IsVisible)
            {
                PalettePopover.IsVisible = false;
                e.Handled = true;
            }
            else if (_isManageMode)
            {
                SetManageMode(false);
                e.Handled = true;
            }
        }
    }

    private void OnScrollBackgroundPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source == ContentScroll || e.Source == BlocksHost)
        {
            var lastText = _note.Blocks.LastOrDefault(b => b.Kind != NoteBlockKind.Image);
            if (lastText is null || _note.Blocks.Last().Kind == NoteBlockKind.Image)
            {
                var p = new NoteBlock { Kind = NoteBlockKind.Paragraph };
                _note.Blocks.Add(p);
                RebuildBlocksVisualTree(p.Id, 0);
            }
            else if (_blockTextBoxes.TryGetValue(lastText.Id, out var tb))
            {
                tb.Focus();
                tb.CaretIndex = tb.Text?.Length ?? 0;
            }
        }
    }

    // =========================================================================
    // Floating Liquid Glass Formatting Pill Actions
    // =========================================================================
    private NoteBlock EnsureFocusedTextBlock()
    {
        if (_focusedBlock is not null && _focusedBlock.Kind != NoteBlockKind.Image && _note.Blocks.Contains(_focusedBlock))
            return _focusedBlock;
        var first = _note.Blocks.FirstOrDefault(b => b.Kind != NoteBlockKind.Image);
        if (first is null)
        {
            first = new NoteBlock { Kind = NoteBlockKind.Paragraph };
            _note.Blocks.Add(first);
            RebuildBlocksVisualTree(first.Id, 0);
        }
        _focusedBlock = first;
        return first;
    }

    private void ToggleBold()
    {
        var b = EnsureFocusedTextBlock();
        b.IsBold = !b.IsBold;
        _note.UpdatedAt = DateTime.Now;
        _coordinator.Storage.ScheduleSave();
        RebuildBlocksVisualTree(b.Id);
    }

    private void ToggleItalic()
    {
        var b = EnsureFocusedTextBlock();
        b.IsItalic = !b.IsItalic;
        _note.UpdatedAt = DateTime.Now;
        _coordinator.Storage.ScheduleSave();
        RebuildBlocksVisualTree(b.Id);
    }

    private void ToggleUnderline()
    {
        var b = EnsureFocusedTextBlock();
        b.IsUnderline = !b.IsUnderline;
        _note.UpdatedAt = DateTime.Now;
        _coordinator.Storage.ScheduleSave();
        RebuildBlocksVisualTree(b.Id);
    }

    private void ToggleStrike()
    {
        var b = EnsureFocusedTextBlock();
        b.IsStrikethrough = !b.IsStrikethrough;
        _note.UpdatedAt = DateTime.Now;
        _coordinator.Storage.ScheduleSave();
        RebuildBlocksVisualTree(b.Id);
    }

    private void ToggleBlockKind(NoteBlockKind kind)
    {
        var b = EnsureFocusedTextBlock();
        b.Kind = b.Kind == kind ? NoteBlockKind.Paragraph : kind;
        if (b.Kind == NoteBlockKind.Heading) b.IsBold = true;
        _note.UpdatedAt = DateTime.Now;
        _coordinator.Storage.ScheduleSave();
        RebuildBlocksVisualTree(b.Id);
    }

    private void UpdateToolbarButtonVisuals()
    {
        bool toolbarDark = _toolbarUseLightIcons || _note.Style == GlassStyleKind.Dark;
        var normalFg = toolbarDark ? Brush("#F1F5F9") : Brush("#1E293B");
        var activeFg = toolbarDark ? Brush("#60A5FA") : Brush("#0A84FF");
        var activeBg = toolbarDark ? Brush("#3C0A84FF") : Brush("#2A0A84FF");

        ToolbarDivider.Background = toolbarDark ? Brush("#30FFFFFF") : Brush("#260F172A");

        var b = _focusedBlock;
        SetFmtBtnState(FmtBold, LblBold, b is not null && (b.IsBold || b.Kind == NoteBlockKind.Heading), activeBg, activeFg, normalFg);
        SetFmtBtnState(FmtItalic, LblItalic, b?.IsItalic == true, activeBg, activeFg, normalFg);
        SetFmtBtnState(FmtUnderline, LblUnderline, b?.IsUnderline == true, activeBg, activeFg, normalFg);
        SetFmtBtnState(FmtStrike, LblStrike, b?.IsStrikethrough == true, activeBg, activeFg, normalFg);
        SetFmtBtnState(FmtHeading, LblHeading, b?.Kind == NoteBlockKind.Heading, activeBg, activeFg, normalFg);

        SetFmtIconState(FmtTodo, IconFmtTodo, b?.Kind == NoteBlockKind.Todo, activeBg, activeFg, normalFg);
        SetFmtIconState(FmtBullet, IconFmtBullet, b?.Kind == NoteBlockKind.Bullet, activeBg, activeFg, normalFg);
        SetFmtIconState(FmtCode, IconFmtCode, b?.Kind == NoteBlockKind.Code, activeBg, activeFg, normalFg);
        SetFmtIconState(FmtImage, IconFmtImage, false, activeBg, activeFg, normalFg);
    }

    private static void SetFmtBtnState(Button btn, TextBlock lbl, bool active, IBrush activeBg, IBrush activeFg, IBrush normalFg)
    {
        btn.Background = active ? activeBg : Brushes.Transparent;
        lbl.Foreground = active ? activeFg : normalFg;
    }

    private static void SetFmtIconState(Button btn, Avalonia.Controls.Shapes.Path icon, bool active, IBrush activeBg, IBrush activeFg, IBrush normalFg)
    {
        btn.Background = active ? activeBg : Brushes.Transparent;
        icon.Stroke = active ? activeFg : normalFg;
    }

    private void OnFmtBoldClick(object? sender, RoutedEventArgs e) => ToggleBold();
    private void OnFmtItalicClick(object? sender, RoutedEventArgs e) => ToggleItalic();
    private void OnFmtUnderlineClick(object? sender, RoutedEventArgs e) => ToggleUnderline();
    private void OnFmtStrikeClick(object? sender, RoutedEventArgs e) => ToggleStrike();
    private void OnFmtTodoClick(object? sender, RoutedEventArgs e) => ToggleBlockKind(NoteBlockKind.Todo);
    private void OnFmtBulletClick(object? sender, RoutedEventArgs e) => ToggleBlockKind(NoteBlockKind.Bullet);
    private void OnFmtHeadingClick(object? sender, RoutedEventArgs e) => ToggleBlockKind(NoteBlockKind.Heading);
    private void OnFmtCodeClick(object? sender, RoutedEventArgs e) => ToggleBlockKind(NoteBlockKind.Code);

    private async void OnInsertImageClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择要插入便签的图片",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("图片文件") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" } }
            }
        });
        if (files.Count == 0) return;
        string? localPath = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath)) return;

        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(localPath);
            InsertImageBytesAfter(EnsureFocusedTextBlock(), bytes);
        }
        catch { }
    }

    private void InsertImageBytesAfter(NoteBlock anchor, byte[] imageBytes)
    {
        string fileName = _coordinator.Storage.SavePastedImage(imageBytes);
        int idx = _note.Blocks.IndexOf(anchor);
        var imgBlock = new NoteBlock { Kind = NoteBlockKind.Image, ImageFileName = fileName };
        int insertAt = idx >= 0 ? idx + 1 : _note.Blocks.Count;
        _note.Blocks.Insert(insertAt, imgBlock);

        // Keep an editable trailing paragraph below the pasted image
        if (insertAt == _note.Blocks.Count - 1)
            _note.Blocks.Add(new NoteBlock { Kind = NoteBlockKind.Paragraph });

        _note.UpdatedAt = DateTime.Now;
        _coordinator.Storage.ScheduleSave();
        RebuildBlocksVisualTree(_note.Blocks[Math.Min(insertAt + 1, _note.Blocks.Count - 1)].Id, 0);
    }

    private void OnFilesDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private void OnFilesDropped(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles();
        if (files is null) return;
        foreach (var f in files)
        {
            string? path = f.TryGetLocalPath();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp")
            {
                try { InsertImageBytesAfter(EnsureFocusedTextBlock(), File.ReadAllBytes(path)); } catch { }
            }
        }
    }

    // =========================================================================
    // VSync Frame-Rate-Independent Smooth Inertial Mouse-Wheel Scrolling
    // =========================================================================
    private void OnSmoothScrollWheel(object? sender, PointerWheelEventArgs e)
    {
        if (Math.Abs(e.Delta.Y) < 0.001) return;
        double maxScroll = Math.Max(0, ContentScroll.Extent.Height - ContentScroll.Viewport.Height);
        if (maxScroll <= 0.5) return;

        e.Handled = true;
        if (!_wheelAnimRunning)
            _wheelTargetOffsetY = ContentScroll.Offset.Y;

        _wheelTargetOffsetY = Math.Clamp(_wheelTargetOffsetY - e.Delta.Y * 68.0, 0, maxScroll);
        if (!_wheelAnimRunning)
        {
            _wheelAnimRunning = true;
            _lastWheelFrame = TimeSpan.Zero;
            RequestAnimationFrame(OnSmoothScrollFrame);
        }
    }

    private void OnSmoothScrollFrame(TimeSpan frameTime)
    {
        if (!_wheelAnimRunning) return;
        double dt = _lastWheelFrame == TimeSpan.Zero ? (1.0 / 60.0) : Math.Clamp((frameTime - _lastWheelFrame).TotalSeconds, 0.001, 0.05);
        _lastWheelFrame = frameTime;

        double cur = ContentScroll.Offset.Y;
        double diff = _wheelTargetOffsetY - cur;
        if (Math.Abs(diff) < 0.35)
        {
            ContentScroll.Offset = new Vector(ContentScroll.Offset.X, _wheelTargetOffsetY);
            _wheelAnimRunning = false;
            return;
        }

        double alpha = 1.0 - Math.Exp(-15.0 * dt);
        ContentScroll.Offset = new Vector(ContentScroll.Offset.X, cur + diff * alpha);
        RequestAnimationFrame(OnSmoothScrollFrame);
    }

    private static SolidColorBrush Brush(string hex) => new(Color.Parse(hex));
}
