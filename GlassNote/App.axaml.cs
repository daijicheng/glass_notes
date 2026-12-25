using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using GlassNote.Services;

namespace GlassNote;

public sealed class App : Application
{
    private AppCoordinator? _coordinator;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _captureToggleItem;
    private NativeMenuItem? _autoStartToggleItem;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _coordinator = new AppCoordinator(desktop);
            SetupTrayIcon();
            _coordinator.StateChanged += RefreshTrayStates;
            _coordinator.Start(Program.StartInTray);

            desktop.ShutdownRequested += (_, _) =>
            {
                if (_trayIcon is not null)
                {
                    _trayIcon.IsVisible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
                _coordinator?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTrayIcon()
    {
        if (_coordinator is null) return;

        var menu = new NativeMenu();

        var newItem = new NativeMenuItem("新建液态玻璃便签  (Alt+Shift+N)");
        newItem.Click += (_, _) => _coordinator.CreateAndOpenNote();
        menu.Items.Add(newItem);

        var drawerItem = new NativeMenuItem("管理所有便签 / 搜索");
        drawerItem.Click += (_, _) => _coordinator.ShowNotesDrawer();
        menu.Items.Add(drawerItem);

        var summonItem = new NativeMenuItem("唤出全部桌面便签  (Alt+N)");
        summonItem.Click += (_, _) => _coordinator.SummonAllOrDrawer();
        menu.Items.Add(summonItem);

        menu.Items.Add(new NativeMenuItemSeparator());

        _captureToggleItem = new NativeMenuItem
        {
            Header = GetCaptureMenuLabel(_coordinator.Storage.Database.Settings.AllowScreenCapture)
        };
        _captureToggleItem.Click += (_, _) =>
            _coordinator.SetAllowScreenCapture(!_coordinator.Storage.Database.Settings.AllowScreenCapture);
        menu.Items.Add(_captureToggleItem);

        _autoStartToggleItem = new NativeMenuItem
        {
            Header = GetAutoStartMenuLabel(_coordinator.Storage.Database.Settings.AutoStart)
        };
        _autoStartToggleItem.Click += (_, _) =>
            _coordinator.SetAutoStart(!_coordinator.Storage.Database.Settings.AutoStart);
        menu.Items.Add(_autoStartToggleItem);

        var openFolderItem = new NativeMenuItem("打开便签数据目录");
        openFolderItem.Click += (_, _) => _coordinator.OpenDataFolder();
        menu.Items.Add(openFolderItem);

        menu.Items.Add(new NativeMenuItemSeparator());

        var exitItem = new NativeMenuItem("退出 GlassNote");
        exitItem.Click += (_, _) => _coordinator.Shutdown();
        menu.Items.Add(exitItem);

        WindowIcon? icon = null;
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://GlassNote/Assets/app_icon.ico"));
            icon = new WindowIcon(stream);
        }
        catch { }

        _trayIcon = new TrayIcon
        {
            ToolTipText = "GlassNote · 液态玻璃便签（点击管理 / 右键菜单）",
            Icon = icon,
            Menu = menu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => _coordinator.ToggleNotesDrawer();

        TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });
    }

    private void RefreshTrayStates()
    {
        if (_coordinator is null) return;
        if (_captureToggleItem is not null)
            _captureToggleItem.Header = GetCaptureMenuLabel(_coordinator.Storage.Database.Settings.AllowScreenCapture);
        if (_autoStartToggleItem is not null)
            _autoStartToggleItem.Header = GetAutoStartMenuLabel(_coordinator.Storage.Database.Settings.AutoStart);
    }

    private static string GetCaptureMenuLabel(bool allow) =>
        allow ? "✓ 允许截屏软件拍到便签（当前：壁纸折射）" : "  允许截屏软件拍到便签（当前：全跨 App 真折射）";

    private static string GetAutoStartMenuLabel(bool enabled) =>
        enabled ? "✓ 开机自动启动" : "  开机自动启动";
}
