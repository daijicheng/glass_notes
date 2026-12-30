using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
        if (args is ["--memory", "handoff" or "wake"]) return MeasureHandoff(args[1] == "wake");
        if (args is ["--memory", "covered"])
        {
            using var behind = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--controlled-background")
                { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
            var line = behind.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            if (!long.TryParse(line, out var handle) || handle == 0)
                throw new InvalidOperationException("No test background");
            return MeasureNativeWindow("covered", (nint)handle);
        }
        if (args is ["--memory", "win32" or "lens" or "capture" or "viewport" or "watch" or "signal" or "gdi" or "radar" or "direct"]) return MeasureNativeWindow(args[1]);
        return RunAvalonia(args);
    }

    private static Stopwatch? wakeClock;

    private static int MeasureHandoff(bool wake)
    {
        using var host = new NativeStillWindow();
        using var process = Process.GetCurrentProcess();
        var samples = new MemorySamples("handoff");
        var elapsed = Stopwatch.StartNew();
        using var renderer = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--still-frame")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("No renderer");
        using var reader = new BinaryReader(renderer.StandardOutput.BaseStream);
        var bounds = new PixelRect(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
        if (bounds.Width is <= 0 or > 4096 || bounds.Height is <= 0 or > 4096)
            throw new InvalidDataException("Bad native frame size");
        var pixels = reader.ReadBytes(checked(bounds.Width * bounds.Height * 4));
        host.Present(bounds, pixels);
        renderer.Refresh();
        process.Refresh();
        Console.WriteLine($"handoff-time={elapsed.ElapsedMilliseconds} totalMiB={(renderer.WorkingSet64 + process.WorkingSet64) >> 20}");
        renderer.StandardInput.Close();
        if (!renderer.WaitForExit(5000) || renderer.ExitCode != 0) return 2;
        using var radar = new DxgiDesktopCapturer();
        if (!radar.Initialize()) return 2;
        int events = 0;
        elapsed.Restart();
        while (elapsed.Elapsed.TotalSeconds < 100)
        {
            while (PeekMessageW(out var msg, 0, 0, 0, 1)) DispatchMessageW(ref msg);
            bool changed = radar.PollViewport(bounds, 50, out bool lost);
            if (changed) events++;
            if (lost) return 2;
            if (wake && elapsed.Elapsed.TotalSeconds >= 5 && (changed || elapsed.Elapsed.TotalSeconds >= 12))
            {
                Console.WriteLine($"resume-trigger={(changed ? "dirty" : "timer")} atMs={elapsed.ElapsedMilliseconds}");
                wakeClock = Stopwatch.StartNew();
                radar.Dispose();
                host.Dispose();
                return RunAvalonia(["--memory", "drag"]);
            }
            if (samples.Record(process, elapsed, 1))
            {
                Console.WriteLine($"pending-changes={events}");
                return samples.Result;
            }
        }
        return 2;
    }

    // No Avalonia application startup. Add a material, then desktop capture.
    private static int MeasureNativeWindow(string mode, nint background = 0)
    {
        const uint popup = 0x80000000, visible = 0x10000000, centerText = 1;
        bool lens = mode != "win32";
        bool layered = mode is "gdi" or "radar";
        nint marker = layered ? CreateWindowExW(0x08000080, "STATIC", "",
            popup | visible | 4, 180, 180, 128, 128, 0, 0, 0, 0) : 0;
        var hwnd = CreateWindowExW(layered ? 0x08080080u : 0x08000080u, "STATIC", "GlassNote test",
            popup | (lens ? 14u : visible | centerText), 100, 120, 510, 450, 0, 0, 0, 0);
        if (hwnd == 0) throw new System.ComponentModel.Win32Exception();
        nint bitmap = 0;
        var capture = mode switch
        {
            "capture" => DesktopBackdropService.Shared,
            "viewport" or "watch" or "direct" or "covered" => DesktopBackdropService.CreateFixedViewport(
                new PixelRect(100, 120, 510, 450), mode switch
                {
                    "watch" => DesktopBackdropService.ViewportMode.Watch,
                    "direct" or "covered" => DesktopBackdropService.ViewportMode.Direct,
                    _ => DesktopBackdropService.ViewportMode.Hybrid
                }),
            _ => null
        };
        bool dirty = true;
        void Changed(PixelRect area) => dirty = true;
        try
        {
            if (capture != null)
            {
                _ = Dispatcher.UIThread;
                capture.RegisterExcludedWindow(hwnd);
                capture.RegisterWindowBounds(1, new PixelRect(100, 120, 510, 450), hwnd);
                capture.FrameUpdated += Changed;
                if (mode is not ("direct" or "covered")) capture.Start();
            }
            if (layered && !SetLayeredWindowAttributes(hwnd, 0, 255, 2))
                throw new InvalidOperationException("Cannot layer the viewer");
            using var radar = mode == "radar" ? new DxgiDesktopCapturer() : null;
            if (radar != null && !radar.Initialize()) throw new InvalidOperationException("DXGI unavailable");
            using var gdi = mode == "gdi" ? new Win32Interop.ReusableGdiCapturer() : null;
            var pixels = gdi != null ? new byte[510 * 450 * 4] : null;
            bool radarWake = false;
            double low = 1, high = 0;
            int validated = 0;
            using var renderer = lens ? new NativeLens() : null;
            using var signal = mode == "signal" ? new ViewportSignal(hwnd, new PixelRect(100,120,510,450)) : null;
            int signals = 0;
            int underBlack = -1, underWhite = -1;
            using var process = Process.GetCurrentProcess();
            var clock = Stopwatch.StartNew();
            var samples = new MemorySamples(mode);
            string? backend = null;
            while (clock.Elapsed.TotalSeconds < 100)
            {
                if (capture != null && backend != capture.ActiveBackendName)
                {
                    backend = capture.ActiveBackendName;
                    Console.WriteLine($"backend {clock.ElapsedMilliseconds} {backend}");
                }
                while (PeekMessageW(out var msg, 0, 0, 0, 1))
                {
                    if (msg.Message == 0x12) return 2;
                    DispatchMessageW(ref msg);
                }
                if (capture != null) Dispatcher.UIThread.RunJobs();
                if (signal?.Changed() == true) Console.WriteLine($"signal {clock.ElapsedMilliseconds} count={++signals}");
                if (radar != null)
                {
                    if (radar.PollViewport(new PixelRect(100,120,510,450), 40, out var lost))
                    {
                        signals++;
                        if (underBlack >= 0 && marker != 0) radarWake = true;
                    }
                    if (lost) throw new InvalidOperationException("DXGI lost");
                }
                if (layered)
                {
                    if (gdi != null)
                    {
                        if (!gdi.CaptureInto(100,120,510,450,pixels!,out bool changed))
                            throw new InvalidOperationException("GDI sensor failed");
                        if (changed && ++signals <= 5) Console.WriteLine($"gdi-change {clock.ElapsedMilliseconds}");
                    }
                    if (marker != 0 && clock.Elapsed.TotalSeconds >= 2 && underBlack < 0)
                    {
                        underBlack = pixels?[(100 * 510 + 140) * 4] ?? 0;
                        DestroyWindow(marker);
                        marker = CreateWindowExW(0x08000080, "STATIC", "", popup | 6, 180, 180, 128, 128, 0, 0, 0, 0);
                        SetWindowPos(marker, hwnd, 180, 180, 128, 128, 0x0050);
                    }
                    if (marker != 0 && clock.Elapsed.TotalSeconds >= 4)
                    {
                        underWhite = pixels?[(100 * 510 + 140) * 4] ?? 0;
                        Console.WriteLine($"marker black={underBlack} white={underWhite} radarWake={radarWake}");
                        DestroyWindow(marker);
                        marker = 0;
                    }
                }
                if (renderer != null && dirty && (capture == null || capture.FrameVersion > 0))
                {
                    dirty = false;
                    nint previous = bitmap;
                    bitmap = renderer.Show(hwnd, capture);
                    if (previous != 0) NativeLens.DeleteObject(previous);
                    else
                    {
                        clock.Restart();
                        if (background != 0)
                        {
                            // Order only the two isolated test windows.
                            if (!SetWindowPos(hwnd, 0, 0, 0, 0, 0, 0x13) ||
                                !SetWindowPos(background, hwnd, 0, 0, 0, 0, 0x13))
                                throw new InvalidOperationException("Cannot position the test background");
                            var below = Win32Interop.CollectBelowIntersectingWindows(hwnd, new PixelRect(100,120,510,450));
                            if (below.Count == 0 || below[^1].Hwnd != background)
                                throw new InvalidOperationException("Test background is occluded");
                        }
                        if (mode is "direct" or "covered") capture!.Start();
                    }
                    if (background != 0 && clock.Elapsed.TotalSeconds is > 1 and < 23)
                    {
                        double level = capture!.SampleRegionLuminance(hwnd, new PixelRect(170,180,180,140));
                        low = Math.Min(level, low);
                        high = Math.Max(level, high);
                        validated++;
                    }
                }
                if ((!lens || bitmap != 0) && samples.Record(process, clock, renderer?.Frames ?? 0))
                {
                    Console.WriteLine($"signals={signals}");
                    if (background != 0)
                    {
                        Console.WriteLine($"updates={validated} range={high-low:F3}");
                        if (validated < 20 || high - low < .15) return 3;
                    }
                    if (mode == "radar" && !radarWake) return 3;
                    return mode == "gdi" && underWhite - underBlack < 100 ? 3 : samples.Result;
                }
                Thread.Sleep(50);
            }
            return 2;
        }
        finally
        {
            if (capture != null)
            {
                capture.FrameUpdated -= Changed;
                capture.UnregisterWindowBounds(1);
                capture.UnregisterExcludedWindow(hwnd);
                capture.Dispose();
            }
            DestroyWindow(hwnd);
            if (marker != 0) DestroyWindow(marker);
            if (bitmap != 0) NativeLens.DeleteObject(bitmap);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateWindowExW(uint ex, string name, string title, uint style,
        int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PeekMessageW(out NativeMessage msg, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint DispatchMessageW(ref NativeMessage msg);

    private static int RunAvalonia(string[] args)
    {
        // Use the benchmark apphost's portable storage, never the user's notes.
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) != "GlassNote.Perf")
            throw new InvalidOperationException("Run GlassNote.Perf.exe directly");
        Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "GlassNoteData"));
        AppBuilder.Configure<GlassNote.App>().UsePlatformDetect()
            .UseLiquidGlassDefaults(skiaMaxGpuResourceSizeBytes: 36L * 1024 * 1024)
            .SetupWithoutStarting();
        if (args is ["--background"] or ["--large-background"] or ["--controlled-background"])
            return RunBackground(args[0] == "--large-background", args[0] == "--controlled-background");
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

        if (args is ["--still-frame"])
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
            service.PrewarmInitialFrameAsync();
            var note = Open(100);
            service.Start();
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var snapshotTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            var settle = Stopwatch.StartNew();
            byte[]? frame = null;
            bool requested = false;
            bool sent = false;
            snapshotTimer.Tick += (_, _) =>
            {
                if (!requested && settle.ElapsedMilliseconds >= 2000 && LiquidGlassDiagnostics.Snapshot.GlassDraws > 0)
                {
                    requested = true;
                    note.FindControl<GlassNote.Controls.AtomicDragCaptureOverlay>("DragCopyOverlay")!.RequestStillFrame(image =>
                    {
                        using var bmp = new SkiaSharp.SKBitmap(image.Width, image.Height,
                            SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
                        if (image.ReadPixels(bmp.Info, bmp.GetPixels(), bmp.RowBytes, 0, 0))
                            Volatile.Write(ref frame, bmp.Bytes);
                    });
                }
                if (Volatile.Read(ref frame) is not { } bytes) return;
                snapshotTimer.Stop();
                if (!Win32Interop.TryGetWindowPhysicalRect(note.TryGetPlatformHandle()!.Handle, out var rc)
                    || rc.Width * rc.Height * 4 != bytes.Length) { cancel.Cancel(); return; }
                using var writer = new BinaryWriter(Console.OpenStandardOutput());
                writer.Write(rc.X); writer.Write(rc.Y);
                writer.Write(rc.Width); writer.Write(rc.Height);
                writer.Write(bytes);
                writer.Flush();
                Console.In.ReadLineAsync().Wait(TimeSpan.FromSeconds(3));
                sent = true;
                cancel.Cancel();
            };
            snapshotTimer.Start();
            Dispatcher.UIThread.MainLoop(cancel.Token);
            snapshotTimer.Stop();
            note.Close();
            service.Dispose();
            return sent ? 0 : 2;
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
                if (wakeClock != null)
                {
                    Console.WriteLine($"resume-first-draw-ms={wakeClock.ElapsedMilliseconds}");
                    wakeClock = null;
                }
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
        private const long limit = 100L << 20;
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
            if (second <= 30) recovered |= ws < limit;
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
    private static int RunBackground(bool large, bool reportHandle)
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
        if (reportHandle) Console.WriteLine(window.TryGetPlatformHandle()!.Handle.ToInt64());
        timer.Start();
        Dispatcher.UIThread.MainLoop(stop.Token);
        timer.Stop();
        window.Close();
        return 0;
    }
}
