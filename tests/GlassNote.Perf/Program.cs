using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GlassNote.Models;
using GlassNote.Services;
using GlassNote.Views;
using LiquidGlassAvaloniaUI;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        return RunAvalonia(args);
    }

    private static int RunAvalonia(string[] args)
    {
        // Use the benchmark apphost's portable storage, never the user's notes.
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) != "GlassNote.Perf")
            throw new InvalidOperationException("Run GlassNote.Perf.exe directly");
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "GlassNoteData"));
        AppBuilder.Configure<GlassNote.App>().UsePlatformDetect()
            .UseLiquidGlassDefaults(skiaMaxGpuResourceSizeBytes: 36L * 1024 * 1024)
            .SetupWithoutStarting();
        if (args is ["--background"] or ["--large-background"])
            return RunBackground(args[0] == "--large-background");
        bool motion = args is ["--motion"] or ["--large-motion"] or ["--memory", "motion"];
        using var background = motion ? Process.Start(Environment.ProcessPath!,
            args[0] == "--large-motion" ? "--large-background" : "--background") : null;
        if (motion) Thread.Sleep(1400);
        using var coordinator = new AppCoordinator(null);
        using var process = Process.GetCurrentProcess();
        var service = DesktopBackdropService.Shared;
        int notifications = 0;
        service.FrameUpdated += _ => notifications++;
        NoteWindow Open(int x)
        {
            var doc = new NoteDocument
            {
                X = x, Y = 120, Width = 340, Height = 300, Style = GlassStyleKind.Lens,
                Blocks = { new NoteBlock { Text = "GlassNote test", Kind = NoteBlockKind.Heading } }
            };
            var window = new NoteWindow(doc, coordinator) { ShowActivated = false };
            window.Show();
            return window;
        }

        if (args is ["--memory", var mode])
        {
            Window? window = null;
            switch (mode)
            {
                case "framework": break;
                case "plain":
                    window = new Window { Width = 340, Height = 300, ShowActivated = false,
                        Content = new TextBlock { Text = "GlassNote test" } };
                    window.Show();
                    break;
                case "single":
                case "motion":
                case "edit":
                case "drag":
                case "close":
                    service.PrewarmInitialFrameAsync();
                    window = Open(100);
                    service.Start();
                    break;
                default: throw new ArgumentException("Unknown memory test mode");
            }
            return MeasureMemory(mode, window, background);
        }
        service.PrewarmInitialFrameAsync();
        var first = Open(100);
        var second = Open(210);
        var third = Open(320);
        third.Topmost = true;
        service.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        int tick = 0;
        var clock = Stopwatch.StartNew();
        long trayVersion = 0;
        long beforeReopen = 0;
        bool passed = true;
        double low = 1, high = 0;
        Console.WriteLine("stage ms cpuMs WS_MiB privateMiB heapMiB frames notify draws luminance");
        timer.Tick += (_, _) =>
        {
            tick++;
            process.Refresh();
            var stage = tick <= 8 ? "overlap" : tick <= 14 ? "apart" : tick <= 20 ? "tray" : "reopen";
            var draws = LiquidGlassDiagnostics.Snapshot.GlassDraws;
            double luminance = stage == "tray" ? 0 : service.SampleRegionLuminance(
                first.TryGetPlatformHandle()!.Handle, new PixelRect(180, 210, 160, 160));
            if (tick is >= 2 and <= 8 or >= 22)
            {
                low = Math.Min(low, luminance);
                high = Math.Max(high, luminance);
            }
            Console.WriteLine($"{stage} {clock.ElapsedMilliseconds} {process.TotalProcessorTime.TotalMilliseconds:F0} " +
                $"{process.WorkingSet64 >> 20} {process.PrivateMemorySize64 >> 20} {GC.GetTotalMemory(false) >> 20} " +
                $"{service.FrameVersion} {notifications} {draws} {luminance:F3}");
            switch (tick)
            {
                case 8:
                    passed &= draws > 0 && (!motion || (notifications > 10 && high - low > 0.15));
                    low = 1;
                    high = 0;
                    second.Position = new PixelPoint(740, 120);
                    third.Position = new PixelPoint(1380, 120);
                    break;
                case 14:
                    third.Close();
                    second.Close();
                    first.Close();
                    break;
                case 16:
                    trayVersion = service.FrameVersion;
                    break;
                case 20:
                    passed &= trayVersion == service.FrameVersion;
                    beforeReopen = draws;
                    first = Open(100);
                    break;
                case 25:
                    passed &= draws > beforeReopen && service.FrameVersion > trayVersion;
                    passed &= !motion || high - low > 0.15;
                    timer.Stop();
                    first.Close();
                    timeout.Cancel();
                    break;
            }
        };
        timer.Start();
        Dispatcher.UIThread.MainLoop(timeout.Token);
        return tick == 25 && passed ? 0 : 1;
    }

    private static int MeasureMemory(string mode, Window? window, Process? background)
    {
        using var process = Process.GetCurrentProcess();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(140));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        var clock = Stopwatch.StartNew();
        var samples = new MemorySamples(mode);
        bool ready = false;
        long drawsBeforeMotion = -1;
        TextBox? editor = null;
        var drag = mode == "drag" ? new DragReplay((NoteWindow)window!) : null;
        timer.Tick += (_, _) =>
        {
            var draws = LiquidGlassDiagnostics.Snapshot.GlassDraws;
            if (!ready)
            {
                if (window is NoteWindow && draws == 0) return;
                if (background != null)
                {
                    if (drawsBeforeMotion == -1) drawsBeforeMotion = draws;
                    if (!background.HasExited) return;
                    if (background.ExitCode != 0 || draws - drawsBeforeMotion < 20)
                        throw new InvalidOperationException("No sustained motion detected");
                }
                if (mode == "edit")
                {
                    if (editor is null)
                    {
                        editor = window!.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "GlassNote test");
                        editor.Focus();
                        editor.Text = "GlassNote test edited";
                        clock.Restart();
                        return;
                    }
                    if (clock.Elapsed.TotalSeconds < 2) return;
                    window!.Focusable = true;
                    window.Focus();
                    if (editor.IsFocused) throw new InvalidOperationException("Editor still focused");
                }
                if (drag != null && !drag.Finished()) return;
                if (mode == "close")
                {
                    window!.Close();
                    window = null;
                }
                ready = true;
                clock.Restart();
            }
            if (!samples.Record(process, clock, draws)) return;
            drag?.VerifyRelease();
            timer.Stop();
            window?.Close();
            stop.Cancel();
        };
        timer.Start();
        Dispatcher.UIThread.MainLoop(stop.Token);
        return samples.Result;
    }

    private sealed class MemorySamples(string mode)
    {
        private const long limit = 200L << 20;
        private readonly long[] samples = new long[60];
        private int second;
        private bool recovered;
        public int Result { get; private set; } = 2;

        public bool Record(Process process, Stopwatch clock, long draws)
        {
            if (clock.Elapsed.TotalSeconds < second) return false;
            if (clock.Elapsed.TotalSeconds >= second + 1)
                throw new TimeoutException("Missed memory sample");
            process.Refresh();
            long ws = process.WorkingSet64;
            Console.WriteLine($"{mode} {second} {ws} {process.PrivateMemorySize64} {GC.GetTotalMemory(false)} {process.TotalProcessorTime.TotalMilliseconds:F0} {draws}");
            if (second <= 30) recovered = ws < limit;
            else samples[second - 31] = ws;
            if (++second <= 90) return false;
            Array.Sort(samples);
            int below = samples.Count(x => x < limit);
            bool passed = recovered && below >= 57;
            Console.WriteLine($"mode={mode} recovered={recovered} below={below}/60 medianMiB={samples[29]/1048576d:F1} p95MiB={samples[56]/1048576d:F1} pass={passed}");
            Result = passed ? 0 : 1;
            return true;
        }
    }

    // A different process is required because WGC skips GlassNote's own windows.
    private static int RunBackground(bool large)
    {
        var window = new Window
        {
            Width = large ? 1520 : 800, Height = large ? 900 : 480, Position = new PixelPoint(20, 20),
            ShowActivated = false, Title = "GlassNote motion test"
        };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(29));
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(large ? 33 : 80) };
        var panel = new Canvas();
        var stripe = new Border { Width = 72, Height = 900, Background = Brushes.SteelBlue };
        if (large)
        {
            panel.Children.Add(stripe);
            window.Content = panel;
        }
        timer.Tick += (_, _) =>
        {
            byte gray = (byte)(130 + 70 * Math.Sin(clock.Elapsed.TotalSeconds * 2));
            window.Background = new SolidColorBrush(Color.FromRgb(gray, gray, gray));
            if (large) Canvas.SetLeft(stripe, 480 + 460 * Math.Sin(clock.Elapsed.TotalSeconds * 1.7));
        };
        window.Show();
        timer.Start();
        Dispatcher.UIThread.MainLoop(stop.Token);
        timer.Stop();
        window.Close();
        return 0;
    }
}
