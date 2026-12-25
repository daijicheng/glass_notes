using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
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

    [STAThread]
    public static void Main(string[] args)
    {
        StartInTray = Array.Exists(args ?? Array.Empty<string>(), a =>
            string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            SignalRunningInstance();
            return;
        }

        StartSingleInstanceListener();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args ?? Array.Empty<string>());
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseLiquidGlassDefaults()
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
