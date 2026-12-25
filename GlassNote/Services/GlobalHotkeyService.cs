using System;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Threading;

namespace GlassNote.Services;

/// <summary>
/// Registers system-wide global hotkeys on a dedicated hidden Win32 message loop:
/// - Alt + N       : Show / focus all open sticky notes (or open drawer)
/// - Alt + Shift+N : Create a new Liquid Glass sticky note immediately
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int HOTKEY_SUMMON_NOTES = 0x5101;
    private const int HOTKEY_NEW_NOTE = 0x5102;
    private const uint WM_QUIT = 0x0012;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, nuint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private Thread? _thread;
    private uint _threadId;
    private volatile bool _disposed;

    public event Action? SummonRequested;
    public event Action? NewNoteRequested;

    public void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(MessageLoop)
        {
            Name = "GlassNote.GlobalHotkeys",
            IsBackground = true
        };
        _thread.Start();
    }

    private void MessageLoop()
    {
        _threadId = GetCurrentThreadId();

        bool r1 = Win32Interop.RegisterHotKey(IntPtr.Zero, HOTKEY_SUMMON_NOTES, Win32Interop.MOD_ALT | Win32Interop.MOD_NOREPEAT, Win32Interop.VK_N);
        bool r2 = Win32Interop.RegisterHotKey(IntPtr.Zero, HOTKEY_NEW_NOTE, Win32Interop.MOD_ALT | Win32Interop.MOD_SHIFT | Win32Interop.MOD_NOREPEAT, Win32Interop.VK_N);

        try
        {
            while (!_disposed && GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == Win32Interop.WM_HOTKEY)
                {
                    int id = (int)msg.wParam;
                    if (id == HOTKEY_SUMMON_NOTES)
                        Dispatcher.UIThread.Post(() => SummonRequested?.Invoke());
                    else if (id == HOTKEY_NEW_NOTE)
                        Dispatcher.UIThread.Post(() => NewNoteRequested?.Invoke());
                }
            }
        }
        finally
        {
            if (r1) Win32Interop.UnregisterHotKey(IntPtr.Zero, HOTKEY_SUMMON_NOTES);
            if (r2) Win32Interop.UnregisterHotKey(IntPtr.Zero, HOTKEY_NEW_NOTE);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_threadId != 0)
        {
            try { PostThreadMessage(_threadId, WM_QUIT, 0, 0); } catch { }
        }
        try { _thread?.Join(300); } catch { }
    }
}
