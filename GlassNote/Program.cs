using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using LiquidGlassAvaloniaUI;
using GlassNote.Services;

namespace GlassNote;

internal sealed class Program
{
    private const string MutexName = "Global\\GlassNote_SingleInstance_Mutex_v1";
    private const string PipeName = "GlassNote_SingleInstance_Pipe_v1";

    public static bool StartInTray { get; private set; }
    public static bool BenchStartup { get; private set; }
    internal static System.Diagnostics.Stopwatch BootStopwatch { get; } = System.Diagnostics.Stopwatch.StartNew();
    internal static Task<NoteStorageService>? PreloadedStorageTask { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        StartInTray = Array.Exists(args ?? Array.Empty<string>(), a =>
            string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
        BenchStartup = Array.Exists(args ?? Array.Empty<string>(), a =>
            string.Equals(a, "--bench-startup", StringComparison.OrdinalIgnoreCase));

        if (!BenchStartup)
        {
            using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool isFirstInstance);
            if (!isFirstInstance)
            {
                SignalRunningInstance();
                return;
            }

            PreloadedStorageTask = Task.Run(() => new NoteStorageService());
            if (!StartInTray)
                DesktopBackdropService.Shared.PrewarmInitialFrameAsync();

            StartSingleInstanceListener();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args ?? Array.Empty<string>());
            return;
        }

        // Isolated startup benchmark mode (never touches user's running instance or notes.json!)
        DesktopBackdropService.Shared.PrewarmInitialFrameAsync();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args ?? Array.Empty<string>());
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Cap Skia GPU resource cache to 36MB (down from 256MB default) to keep RAM ultra-tight on unified GPUs!
            .UseLiquidGlassDefaults(skiaMaxGpuResourceSizeBytes: 36L * 1024L * 1024L)
            .LogToTrace();

    private static void SignalRunningInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(600);
            using var writer = new StreamWriter(client);
            writer.WriteLine("SUMMON");
            writer.Flush();
        }
        catch { }
    }

    private static void StartSingleInstanceListener()
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1);
                    server.WaitForConnection();
                    using var reader = new StreamReader(server);
                    string? cmd = reader.ReadLine();
                    if (cmd == "SUMMON")
                    {
                        Dispatcher.UIThread.Post(() => AppCoordinator.Current?.SummonAllOrDrawer());
                    }
                }
                catch
                {
                    Thread.Sleep(250);
                }
            }
        })
        {
            Name = "GlassNote.SingleInstanceIpc",
            IsBackground = true
        };
        thread.Start();
    }
}
