using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;

namespace GlassNote.Services;

/// <summary>
/// Zero-dependency pure-COM Windows.Graphics.Capture (WGC) per-window HDR capturer.
/// - Captures individual windows strictly BELOW a GlassNote window in native 16-bit
///   <c>DirectXPixelFormat.R16G16B16A16Float</c> (unclipped scRGB HDR!) with NO yellow border
///   (<c>IsBorderRequired = false</c>) and NO cursor (<c>IsCursorCaptureEnabled = false</c>).
/// - Shares the exact same ID3D11Device + hue-preserving FP16->sRGB8 LUTs as DxgiDesktopCapturer,
///   guaranteeing 0.0 color seam between pixels outside a note and HDR pixels behind a note!
/// - Blends premultiplied FP16 alpha cleanly over the desktop backdrop so Win11 rounded window
///   corners never show black corner artifacts.
/// - Automatically prunes idle capture sessions after 4 seconds so VRAM/CPU stay minimal.
/// </summary>
internal sealed unsafe class WgcWindowCapturer : IDisposable
{
    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid IID_IGraphicsCaptureItem = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid IID_IDirect3D11CaptureFramePoolStatics2 = new("589b103f-6bbc-5df5-a991-02e28b3b66d5");
    private static readonly Guid IID_IGraphicsCaptureSession2 = new("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
    private static readonly Guid IID_IGraphicsCaptureSession3 = new("f2cdd966-22ae-5ea1-9596-3a289344c3be");
    private static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");
    private static readonly Guid IID_IClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    private const int DirectXPixelFormat_R16G16B16A16Float = 10;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_CPU_ACCESS_READ = 0x20000;
    private const uint D3D11_MAP_READ = 1;
    private const uint DXGI_FORMAT_R16G16B16A16_FLOAT = 10;
    private const int MaxCachedSessions = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeInt32 { public int Width; public int Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_BOX
    {
        public uint left, top, front, right, bottom, back;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch, DepthPitch;
    }

    [DllImport("combase.dll")] private static extern int RoInitialize(int initType);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string src, uint len, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    private sealed class WindowSession : IDisposable
    {
        public IntPtr Hwnd;
        public IntPtr Item;
        public IntPtr FramePool;
        public IntPtr Session;
        public IntPtr LastFrame;
        public IntPtr LastSurface;
        public IntPtr LastGpuTex;
        public int PoolWidth;
        public int PoolHeight;
        public long LastUsedMs;

        public void ReleaseLastFrame()
        {
            SafeRelease(ref LastGpuTex);
            SafeRelease(ref LastSurface);
            SafeCloseAndRelease(ref LastFrame);
        }

        public void Dispose()
        {
            ReleaseLastFrame();
            SafeCloseAndRelease(ref Session);
            SafeCloseAndRelease(ref FramePool);
            SafeRelease(ref Item);
        }
    }

    private readonly Dictionary<IntPtr, WindowSession> _sessions = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    // Borrowed (non-owned) D3D11 device/context from DxgiDesktopCapturer
    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _winrtDevice;
    private IntPtr _itemInteropFactory;
    private IntPtr _framePoolStatics2;

    // Single small reusable FP16 staging texture sized to the note crop (~425x688 = 2.3MB!)
    private IntPtr _stagingTex;
    private uint _stagingW;
    private uint _stagingH;
    private bool _roInitialized;
    private bool _disposed;

    public bool IsAvailable => !_disposed && _winrtDevice != IntPtr.Zero && _itemInteropFactory != IntPtr.Zero && _framePoolStatics2 != IntPtr.Zero;

    public bool AttachToDevice(IntPtr d3dDevice, IntPtr d3dContext)
    {
        if (_disposed || d3dDevice == IntPtr.Zero || d3dContext == IntPtr.Zero)
            return false;

        if (_d3dDevice == d3dDevice && IsAvailable)
            return true;

        ReleaseDeviceResources();

        if (!_roInitialized)
        {
            RoInitialize(1); // RO_INIT_MULTITHREADED (S_OK or S_FALSE or RPC_E_CHANGED_MODE are all fine)
            _roInitialized = true;
        }

        Guid dxgiIid = IID_IDXGIDevice;
        if (((delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(d3dDevice, 0))(d3dDevice, ref dxgiIid, out IntPtr dxgiDev) < 0 || dxgiDev == IntPtr.Zero)
            return false;

        try
        {
            if (CreateDirect3D11DeviceFromDXGIDevice(dxgiDev, out _winrtDevice) < 0 || _winrtDevice == IntPtr.Zero)
                return false;
        }
        finally
        {
            SafeRelease(ref dxgiDev);
        }

        if (_itemInteropFactory == IntPtr.Zero)
        {
            const string itemClass = "Windows.Graphics.Capture.GraphicsCaptureItem";
            if (WindowsCreateString(itemClass, (uint)itemClass.Length, out IntPtr hs) >= 0)
            {
                Guid iid = IID_IGraphicsCaptureItemInterop;
                RoGetActivationFactory(hs, ref iid, out _itemInteropFactory);
                WindowsDeleteString(hs);
            }
        }

        if (_framePoolStatics2 == IntPtr.Zero)
        {
            const string poolClass = "Windows.Graphics.Capture.Direct3D11CaptureFramePool";
            if (WindowsCreateString(poolClass, (uint)poolClass.Length, out IntPtr hs) >= 0)
            {
                Guid iid = IID_IDirect3D11CaptureFramePoolStatics2;
                RoGetActivationFactory(hs, ref iid, out _framePoolStatics2);
                WindowsDeleteString(hs);
            }
        }

        if (_itemInteropFactory == IntPtr.Zero || _framePoolStatics2 == IntPtr.Zero)
        {
            ReleaseDeviceResources();
            return false;
        }

        _d3dDevice = d3dDevice;
        _d3dContext = d3dContext;
        return true;
    }

    public void PruneIdleSessions(long maxIdleMs = 4000)
    {
        if (_sessions.Count == 0) return;
        long now = _clock.ElapsedMilliseconds;
        List<IntPtr>? dead = null;
        foreach (var kv in _sessions)
        {
            if (now - kv.Value.LastUsedMs > maxIdleMs)
            {
                dead ??= new List<IntPtr>();
                dead.Add(kv.Key);
            }
        }
        if (dead is not null)
        {
            foreach (var k in dead)
            {
                _sessions[k].Dispose();
                _sessions.Remove(k);
            }
        }
    }

    /// <summary>
    /// Captures the native 16-bit FP16 HDR pixels of <paramref name="targetHwnd"/> strictly inside
    /// <paramref name="clipScreenRect"/> (a GlassNote's exact physical rect) and composites them
    /// onto <paramref name="targetBuffer"/> using the EXACT same hue-preserving LUTs as DXGI 1.5!
    /// </summary>
    public bool CompositeWindowSubRect(
        IntPtr targetHwnd,
        PixelRect extBounds,
        PixelRect clipScreenRect,
        byte[] targetBuffer,
        int virtualLeft,
        int virtualTop,
        int virtualWidth,
        int virtualHeight,
        object? bufferWriteLock,
        float[] normLinearLut,
        byte[] srgbFastLut,
        byte[] linearToSrgb4096Lut)
    {
        if (!IsAvailable || targetHwnd == IntPtr.Zero || targetBuffer.Length < virtualWidth * virtualHeight * 4)
            return false;

        // Intersect window's visible DWM frame with the note rect and virtual screen
        int ix0 = Math.Max(Math.Max(extBounds.X, clipScreenRect.X), virtualLeft);
        int iy0 = Math.Max(Math.Max(extBounds.Y, clipScreenRect.Y), virtualTop);
        int ix1 = Math.Min(Math.Min(extBounds.Right, clipScreenRect.Right), virtualLeft + virtualWidth);
        int iy1 = Math.Min(Math.Min(extBounds.Bottom, clipScreenRect.Bottom), virtualTop + virtualHeight);
        int cw = ix1 - ix0;
        int ch = iy1 - iy0;
        if (cw <= 0 || ch <= 0)
            return false;

        var ws = GetOrCreateSession(targetHwnd, out bool newlyCreated);
        if (ws is null)
            return false;

        ws.LastUsedMs = _clock.ElapsedMilliseconds;

        // Check if window resized since pool creation
        if (((delegate* unmanaged[Stdcall]<IntPtr, out SizeInt32, int>)GetVtbl(ws.Item, 7))(ws.Item, out SizeInt32 curSize) < 0
            || curSize.Width <= 0 || curSize.Height <= 0)
        {
            RemoveSession(targetHwnd);
            return false;
        }

        if (curSize.Width != ws.PoolWidth || curSize.Height != ws.PoolHeight)
        {
            ws.ReleaseLastFrame();
            int hrRec = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeInt32, int>)GetVtbl(ws.FramePool, 6))(
                ws.FramePool, _winrtDevice, DirectXPixelFormat_R16G16B16A16Float, 1, curSize);
            if (hrRec < 0)
            {
                RemoveSession(targetHwnd);
                return false;
            }
            ws.PoolWidth = curSize.Width;
            ws.PoolHeight = curSize.Height;
            newlyCreated = true;
        }

        // Drain frame pool to grab the newest available frame (wait up to 48ms on brand-new session)
        IntPtr newestFrame = IntPtr.Zero;
        int maxWaitAttempts = (newlyCreated || ws.LastGpuTex == IntPtr.Zero) ? 16 : 1;
        for (int attempt = 0; attempt < maxWaitAttempts; attempt++)
        {
            while (true)
            {
                int hrNext = ((delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtbl(ws.FramePool, 7))(ws.FramePool, out IntPtr next);
                if (hrNext < 0 || next == IntPtr.Zero) break;
                SafeCloseAndRelease(ref newestFrame);
                newestFrame = next;
            }
            if (newestFrame != IntPtr.Zero) break;
            if (attempt + 1 < maxWaitAttempts) Thread.Sleep(3);
        }

        if (newestFrame != IntPtr.Zero)
        {
            if (TryExtractGpuTexture(newestFrame, out IntPtr surf, out IntPtr gpuTex))
            {
                ws.ReleaseLastFrame();
                ws.LastFrame = newestFrame;
                ws.LastSurface = surf;
                ws.LastGpuTex = gpuTex;
            }
            else
            {
                SafeCloseAndRelease(ref newestFrame);
            }
        }

        if (ws.LastGpuTex == IntPtr.Zero)
            return false;

        ((delegate* unmanaged[Stdcall]<IntPtr, out D3D11_TEXTURE2D_DESC, void>)GetVtbl(ws.LastGpuTex, 10))(ws.LastGpuTex, out D3D11_TEXTURE2D_DESC td);
        if (td.Format != DXGI_FORMAT_R16G16B16A16_FLOAT)
            return false;

        int srcX = ix0 - extBounds.X;
        int srcY = iy0 - extBounds.Y;
        if (srcX < 0) { ix0 -= srcX; cw += srcX; srcX = 0; }
        if (srcY < 0) { iy0 -= srcY; ch += srcY; srcY = 0; }
        if (srcX + cw > (int)td.Width) cw = (int)td.Width - srcX;
        if (srcY + ch > (int)td.Height) ch = (int)td.Height - srcY;
        if (cw <= 0 || ch <= 0)
            return false;

        if (!EnsureStagingTexture((uint)cw, (uint)ch))
            return false;

        // GPU-copy ONLY the tiny note intersection box (~425x688) into our small staging texture!
        var box = new D3D11_BOX
        {
            left = (uint)srcX,
            top = (uint)srcY,
            front = 0,
            right = (uint)(srcX + cw),
            bottom = (uint)(srcY + ch),
            back = 1
        };
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11_BOX*, void>)GetVtbl(_d3dContext, 46))(
            _d3dContext, _stagingTex, 0, 0, 0, 0, ws.LastGpuTex, 0, &box);

        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, out D3D11_MAPPED_SUBRESOURCE, int>)GetVtbl(_d3dContext, 14))(
            _d3dContext, _stagingTex, 0, D3D11_MAP_READ, 0, out D3D11_MAPPED_SUBRESOURCE mapped) < 0 || mapped.pData == IntPtr.Zero)
            return false;

        try
        {
            int dstOffX = ix0 - virtualLeft;
            int dstOffY = iy0 - virtualTop;
            int dstStride = virtualWidth * 4;
            int srcStride = (int)mapped.RowPitch;

            if (bufferWriteLock is not null) Monitor.Enter(bufferWriteLock);
            try
            {
                fixed (byte* dstBase = targetBuffer)
                fixed (float* linPtr = normLinearLut)
                fixed (byte* fastPtr = srgbFastLut)
                fixed (byte* toSrgbPtr = linearToSrgb4096Lut)
                {
                    byte* srcBase = (byte*)mapped.pData;
                    for (int row = 0; row < ch; row++)
                    {
                        ushort* sp = (ushort*)(srcBase + (long)row * srcStride);
                        byte* dp = dstBase + (long)(dstOffY + row) * dstStride + dstOffX * 4;
                        for (int col = 0; col < cw; col++)
                        {
                            ushort hr = sp[0], hg = sp[1], hb = sp[2], ha = sp[3];
                            sp += 4;

                            // Inspect FP16 alpha to preserve Win11 rounded corners over desktop wallpaper!
                            float alpha = (float)BitConverter.UInt16BitsToHalf(ha);
                            if (alpha <= 0.005f)
                            {
                                dp += 4;
                                continue;
                            }

                            byte rb, gb, bb;
                            if (alpha >= 0.99f)
                            {
                                float rf = linPtr[hr], gf = linPtr[hg], bf = linPtr[hb];
                                float maxC = rf > gf ? (rf > bf ? rf : bf) : (gf > bf ? gf : bf);
                                if (maxC <= 1.0f)
                                {
                                    rb = fastPtr[hr];
                                    gb = fastPtr[hg];
                                    bb = fastPtr[hb];
                                }
                                else
                                {
                                    // Identical hue-preserving HDR normalization to DxgiDesktopCapturer!
                                    float inv = 4095.0f / maxC;
                                    rb = toSrgbPtr[Math.Clamp((int)(rf * inv + 0.5f), 0, 4095)];
                                    gb = toSrgbPtr[Math.Clamp((int)(gf * inv + 0.5f), 0, 4095)];
                                    bb = toSrgbPtr[Math.Clamp((int)(bf * inv + 0.5f), 0, 4095)];
                                }

                                dp[0] = bb;
                                dp[1] = gb;
                                dp[2] = rb;
                                dp[3] = 255;
                            }
                            else
                            {
                                // Un-premultiply linear scRGB on anti-aliased Win11 rounded corners before sRGB blend
                                float a = Math.Clamp(alpha, 0.005f, 1.0f);
                                float invAlpha = 1.0f / a;
                                float rf = linPtr[hr] * invAlpha;
                                float gf = linPtr[hg] * invAlpha;
                                float bf = linPtr[hb] * invAlpha;
                                float maxC = rf > gf ? (rf > bf ? rf : bf) : (gf > bf ? gf : bf);
                                float scale = maxC > 1.0f ? (4095.0f / maxC) : 4095.0f;
                                rb = toSrgbPtr[Math.Clamp((int)(rf * scale + 0.5f), 0, 4095)];
                                gb = toSrgbPtr[Math.Clamp((int)(gf * scale + 0.5f), 0, 4095)];
                                bb = toSrgbPtr[Math.Clamp((int)(bf * scale + 0.5f), 0, 4095)];

                                float invA = 1.0f - a;
                                dp[0] = (byte)Math.Clamp((int)(bb * a + dp[0] * invA + 0.5f), 0, 255);
                                dp[1] = (byte)Math.Clamp((int)(gb * a + dp[1] * invA + 0.5f), 0, 255);
                                dp[2] = (byte)Math.Clamp((int)(rb * a + dp[2] * invA + 0.5f), 0, 255);
                                dp[3] = 255;
                            }
                            dp += 4;
                        }
                    }
                }
            }
            finally
            {
                if (bufferWriteLock is not null) Monitor.Exit(bufferWriteLock);
            }
            return true;
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)GetVtbl(_d3dContext, 15))(_d3dContext, _stagingTex, 0);
        }
    }

    private WindowSession? GetOrCreateSession(IntPtr hwnd, out bool newlyCreated)
    {
        newlyCreated = false;
        if (_sessions.TryGetValue(hwnd, out var existing))
            return existing;

        // Evict oldest session if at cache limit
        if (_sessions.Count >= MaxCachedSessions)
        {
            IntPtr oldestKey = IntPtr.Zero;
            long oldestMs = long.MaxValue;
            foreach (var kv in _sessions)
            {
                if (kv.Value.LastUsedMs < oldestMs)
                {
                    oldestMs = kv.Value.LastUsedMs;
                    oldestKey = kv.Key;
                }
            }
            if (oldestKey != IntPtr.Zero) RemoveSession(oldestKey);
        }

        Guid itemIid = IID_IGraphicsCaptureItem;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ref Guid, out IntPtr, int>)GetVtbl(_itemInteropFactory, 3))(
            _itemInteropFactory, hwnd, ref itemIid, out IntPtr item);
        if (hr < 0 || item == IntPtr.Zero)
            return null;

        if (((delegate* unmanaged[Stdcall]<IntPtr, out SizeInt32, int>)GetVtbl(item, 7))(item, out SizeInt32 size) < 0
            || size.Width <= 0 || size.Height <= 0)
        {
            SafeRelease(ref item);
            return null;
        }

        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeInt32, out IntPtr, int>)GetVtbl(_framePoolStatics2, 6))(
            _framePoolStatics2, _winrtDevice, DirectXPixelFormat_R16G16B16A16Float, 1, size, out IntPtr framePool);
        if (hr < 0 || framePool == IntPtr.Zero)
        {
            SafeRelease(ref item);
            return null;
        }

        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)GetVtbl(framePool, 10))(
            framePool, item, out IntPtr session);
        if (hr < 0 || session == IntPtr.Zero)
        {
            SafeCloseAndRelease(ref framePool);
            SafeRelease(ref item);
            return null;
        }

        // Disable cursor capture & Win11 yellow capture border
        Guid s2Iid = IID_IGraphicsCaptureSession2;
        if (((delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(session, 0))(session, ref s2Iid, out IntPtr s2) >= 0 && s2 != IntPtr.Zero)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)GetVtbl(s2, 7))(s2, 0);
            SafeRelease(ref s2);
        }

        Guid s3Iid = IID_IGraphicsCaptureSession3;
        if (((delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(session, 0))(session, ref s3Iid, out IntPtr s3) >= 0 && s3 != IntPtr.Zero)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)GetVtbl(s3, 7))(s3, 0);
            SafeRelease(ref s3);
        }

        hr = ((delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(session, 6))(session);
        if (hr < 0)
        {
            SafeCloseAndRelease(ref session);
            SafeCloseAndRelease(ref framePool);
            SafeRelease(ref item);
            return null;
        }

        var ws = new WindowSession
        {
            Hwnd = hwnd,
            Item = item,
            FramePool = framePool,
            Session = session,
            PoolWidth = size.Width,
            PoolHeight = size.Height,
            LastUsedMs = _clock.ElapsedMilliseconds
        };
        _sessions[hwnd] = ws;
        newlyCreated = true;
        return ws;
    }

    private void RemoveSession(IntPtr hwnd)
    {
        if (_sessions.TryGetValue(hwnd, out var s))
        {
            s.Dispose();
            _sessions.Remove(hwnd);
        }
    }

    private static bool TryExtractGpuTexture(IntPtr frame, out IntPtr surface, out IntPtr gpuTex)
    {
        surface = IntPtr.Zero;
        gpuTex = IntPtr.Zero;
        if (((delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtbl(frame, 6))(frame, out surface) < 0 || surface == IntPtr.Zero)
            return false;

        Guid accessIid = IID_IDirect3DDxgiInterfaceAccess;
        if (((delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(surface, 0))(surface, ref accessIid, out IntPtr access) < 0 || access == IntPtr.Zero)
        {
            SafeRelease(ref surface);
            return false;
        }

        try
        {
            Guid texIid = IID_ID3D11Texture2D;
            if (((delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(access, 3))(access, ref texIid, out gpuTex) < 0 || gpuTex == IntPtr.Zero)
            {
                SafeRelease(ref surface);
                return false;
            }
            return true;
        }
        finally
        {
            SafeRelease(ref access);
        }
    }

    private bool EnsureStagingTexture(uint minW, uint minH)
    {
        if (_stagingTex != IntPtr.Zero && _stagingW >= minW && _stagingH >= minH)
            return true;

        SafeRelease(ref _stagingTex);
        uint w = Math.Max(minW, _stagingW);
        uint h = Math.Max(minH, _stagingH);
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = w,
            Height = h,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleCount = 1,
            SampleQuality = 0,
            Usage = D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = D3D11_CPU_ACCESS_READ,
            MiscFlags = 0
        };

        if (((delegate* unmanaged[Stdcall]<IntPtr, ref D3D11_TEXTURE2D_DESC, IntPtr, out IntPtr, int>)GetVtbl(_d3dDevice, 5))(_d3dDevice, ref desc, IntPtr.Zero, out IntPtr tex) < 0 || tex == IntPtr.Zero)
            return false;

        _stagingTex = tex;
        _stagingW = w;
        _stagingH = h;
        return true;
    }

    private static IntPtr GetVtbl(IntPtr comPtr, int index)
    {
        IntPtr vtbl = *(IntPtr*)comPtr;
        return *((IntPtr*)vtbl + index);
    }

    private static void SafeRelease(ref IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVtbl(ptr, 2))(ptr);
            ptr = IntPtr.Zero;
        }
    }

    private static void SafeCloseAndRelease(ref IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        Guid closableIid = IID_IClosable;
        if (((delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(ptr, 0))(ptr, ref closableIid, out IntPtr c) >= 0 && c != IntPtr.Zero)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(c, 6))(c);
            SafeRelease(ref c);
        }
        SafeRelease(ref ptr);
    }

    public void ReleaseDeviceResources()
    {
        foreach (var s in _sessions.Values) s.Dispose();
        _sessions.Clear();
        SafeRelease(ref _stagingTex);
        _stagingW = 0;
        _stagingH = 0;
        SafeRelease(ref _winrtDevice);
        _d3dDevice = IntPtr.Zero;
        _d3dContext = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseDeviceResources();
        SafeRelease(ref _framePoolStatics2);
        SafeRelease(ref _itemInteropFactory);
    }
}
