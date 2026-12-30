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
    private const uint D3D11_USAGE_DEFAULT = 0;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_CPU_ACCESS_READ = 0x20000;
    private const uint D3D11_MAP_READ = 1;
    private const uint DXGI_FORMAT_R16G16B16A16_FLOAT = 10;
    internal int SessionLimit { get; set; } = 4;
    internal bool FixedCrop { get; init; }
    private const int FramePoolBufferCount = 2;
    private PixelRect[] _noteRegions = Array.Empty<PixelRect>();
    private long _batch;

    internal void BeginBatch(PixelRect[] noteRegions)
    {
        _noteRegions = noteRegions;
        _batch++;
    }

    // Adjacent notes often sample the same source. Fit their union into the
    // former single-note (+128 on each side) budget, never a full desktop union.
    private PixelRect GetReadRegion(PixelRect request, PixelRect window)
    {
        var region = request;
        long limit = (long)(request.Width + 256) * (request.Height + 256);
        foreach (var note in _noteRegions)
        {
            if (!note.Intersects(region)) continue;
            var merged = region.Union(note.Intersect(window));
            if ((long)(merged.Width + 32) * (merged.Height + 32) <= limit)
                region = merged;
        }
        return region;
    }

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
        public byte[] SrgbCache = Array.Empty<byte>();
        public int SrgbOffX;
        public int SrgbOffY;
        public int SrgbW;
        public int SrgbH;
        public bool SrgbValid;
        public bool SrgbIsFullWindow;
        public bool InteriorAllOpaque;
        public IntPtr LargeGpuTex;
        public uint LargeGpuW;
        public uint LargeGpuH;
        public int PoolWidth;
        public int PoolHeight;
        public long LastUsedMs;
        public long LastBatch = -1;

        public void ReleaseCachedTexture()
        {
            SrgbValid = false;
            SrgbIsFullWindow = false;
            SrgbOffX = 0;
            SrgbOffY = 0;
            SrgbW = 0;
            SrgbH = 0;
            InteriorAllOpaque = false;
            SafeRelease(ref LargeGpuTex);
            LargeGpuW = 0;
            LargeGpuH = 0;
        }

        public void Dispose()
        {
            ReleaseCachedTexture();
            SrgbCache = Array.Empty<byte>();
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
    private long _lastReadbackMs;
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
        long now = _clock.ElapsedMilliseconds;
        if (_stagingTex != IntPtr.Zero && now - _lastReadbackMs >= 15000)
            ReleaseReadback();
        if (_sessions.Count == 0) return;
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
    public bool IsSessionInteriorOpaque(IntPtr hwnd) =>
        _sessions.TryGetValue(hwnd, out var ws) && ws.SrgbValid && ws.InteriorAllOpaque;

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
        byte[] linearToSrgb4096Lut,
        out bool hadNewFrame)
    {
        hadNewFrame = false;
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
            ws.ReleaseCachedTexture();
            int hrRec = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeInt32, int>)GetVtbl(ws.FramePool, 6))(
                ws.FramePool, _winrtDevice, DirectXPixelFormat_R16G16B16A16Float, FramePoolBufferCount, curSize);
            if (hrRec < 0)
            {
                RemoveSession(targetHwnd);
                return false;
            }
            ws.PoolWidth = curSize.Width;
            ws.PoolHeight = curSize.Height;
            newlyCreated = true;
        }

        // Drain frame pool to grab the newest available frame (wait up to 48ms on brand-new/empty session).
        // Convert directly into ws.SrgbCache and IMMEDIATELY close newestFrame so 100% of pool buffers remain free
        // and subsequent drag frames (hadNewFrame == false) blit from RAM in ~0.04ms with ZERO D3D11 stalls!
        IntPtr newestFrame = IntPtr.Zero;
        // Reuse a source frame within this capture pass. A later pass always polls again.
        int maxWaitAttempts = (newlyCreated || !ws.SrgbValid) ? 16 :
            (_batch != 0 && ws.LastBatch == _batch ? 0 : 1);
        ws.LastBatch = _batch;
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

        int srcX = ix0 - extBounds.X;
        int srcY = iy0 - extBounds.Y;
        if (srcX < 0) { ix0 -= srcX; cw += srcX; srcX = 0; }
        if (srcY < 0) { iy0 -= srcY; ch += srcY; srcY = 0; }

        var read = GetReadRegion(new PixelRect(ix0, iy0, cw, ch), extBounds);
        int readX = read.X - extBounds.X, readY = read.Y - extBounds.Y;
        if (newestFrame != IntPtr.Zero)
        {
            IntPtr surf = IntPtr.Zero;
            IntPtr gpuTex = IntPtr.Zero;
            try
            {
                if (TryExtractGpuTexture(newestFrame, out surf, out gpuTex))
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, out D3D11_TEXTURE2D_DESC, void>)GetVtbl(gpuTex, 10))(gpuTex, out D3D11_TEXTURE2D_DESC srcDesc);
                    if (srcDesc.Format == DXGI_FORMAT_R16G16B16A16_FLOAT)
                    {
                        bool isLarge = (long)srcDesc.Width * srcDesc.Height > 1_100_000;
                        if (isLarge)
                        {
                            // Retain the source for subsequent crops without holding a WGC frame.
                            if (!FixedCrop && EnsureLargeGpuTexture(ws, srcDesc.Width, srcDesc.Height))
                            {
                                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)GetVtbl(_d3dContext, 47))(
                                    _d3dContext, ws.LargeGpuTex, gpuTex);
                            }
                            if (UpdateSrgbCropFromGpu(ws, gpuTex, srcDesc.Width, srcDesc.Height, readX, readY, read.Width, read.Height, 16, normLinearLut, srgbFastLut, linearToSrgb4096Lut))
                                hadNewFrame = true;
                        }
                        else
                        {
                            SafeRelease(ref ws.LargeGpuTex);
                            ws.LargeGpuW = 0;
                            ws.LargeGpuH = 0;
                            if (UpdateSrgbCropFromGpu(ws, gpuTex, srcDesc.Width, srcDesc.Height, 0, 0, (int)srcDesc.Width, (int)srcDesc.Height, 0, normLinearLut, srgbFastLut, linearToSrgb4096Lut))
                            {
                                ws.SrgbIsFullWindow = true;
                                hadNewFrame = true;
                            }
                        }
                    }
                }
            }
            finally
            {
                SafeRelease(ref gpuTex);
                SafeRelease(ref surf);
                SafeCloseAndRelease(ref newestFrame);
            }
        }

        // If a large window moved outside its cached padded crop without emitting a new frame,
        // re-crop instantly from ws.LargeGpuTex (0 wait!).
        bool coversRequest = ws.SrgbValid
            && srcX >= ws.SrgbOffX
            && srcY >= ws.SrgbOffY
            && Math.Min(srcX + cw, ws.PoolWidth) <= (ws.SrgbOffX + ws.SrgbW)
            && Math.Min(srcY + ch, ws.PoolHeight) <= (ws.SrgbOffY + ws.SrgbH);

        if ((!ws.SrgbValid || (!ws.SrgbIsFullWindow && !coversRequest)) && ws.LargeGpuTex != IntPtr.Zero)
        {
            // Retain more movement margin for a static source moving under a single note.
            int pad = _noteRegions.Length > 1 ? 16 : 128;
            if (!UpdateSrgbCropFromGpu(ws, ws.LargeGpuTex, ws.LargeGpuW, ws.LargeGpuH,
                readX, readY, read.Width, read.Height, pad, normLinearLut, srgbFastLut, linearToSrgb4096Lut))
                return false;
        }

        if (!ws.SrgbValid || (FixedCrop && !coversRequest))
            return false;

        int winW = ws.LargeGpuW > 0 ? (int)ws.LargeGpuW : ws.SrgbW;
        int winH = ws.LargeGpuH > 0 ? (int)ws.LargeGpuH : ws.SrgbH;
        int localX = srcX - ws.SrgbOffX;
        int localY = srcY - ws.SrgbOffY;
        if (localX < 0) { ix0 -= localX; cw += localX; srcX -= localX; localX = 0; }
        if (localY < 0) { iy0 -= localY; ch += localY; srcY -= localY; localY = 0; }
        if (localX + cw > ws.SrgbW) cw = ws.SrgbW - localX;
        if (localY + ch > ws.SrgbH) ch = ws.SrgbH - localY;
        if (cw <= 0 || ch <= 0)
            return false;

        // Ultra-fast CPU sRGB8 blit (~0.04ms for 445x707!)
        int dstOffX = ix0 - virtualLeft;
        int dstOffY = iy0 - virtualTop;
        int dstStride = virtualWidth * 4;
        int srcStride = ws.SrgbW * 4;
        int copyBytes = cw * 4;
        bool useOpaqueRowFast = ws.InteriorAllOpaque;

        if (bufferWriteLock is not null) Monitor.Enter(bufferWriteLock);
        try
        {
            fixed (byte* srcBase = ws.SrgbCache)
            fixed (byte* dstBase = targetBuffer)
            {
                for (int row = 0; row < ch; row++)
                {
                    int winY = srcY + row;
                    byte* sp = srcBase + (long)(localY + row) * srcStride + localX * 4;
                    byte* dp = dstBase + (long)(dstOffY + row) * dstStride + dstOffX * 4;

                    // Interior rows of normal Win11 windows are 100% opaque -> single bulk memcpy!
                    if (useOpaqueRowFast && winY >= 12 && winY < winH - 12 && srcX >= 12 && srcX + cw <= winW - 12)
                    {
                        Buffer.MemoryCopy(sp, dp, copyBytes, copyBytes);
                        continue;
                    }

                    for (int col = 0; col < cw; col++)
                    {
                        byte a = sp[3];
                        if (a == 255)
                        {
                            dp[0] = sp[0];
                            dp[1] = sp[1];
                            dp[2] = sp[2];
                            dp[3] = 255;
                        }
                        else if (a != 0)
                        {
                            int invA = 255 - a;
                            dp[0] = (byte)((sp[0] * a + dp[0] * invA + 127) / 255);
                            dp[1] = (byte)((sp[1] * a + dp[1] * invA + 127) / 255);
                            dp[2] = (byte)((sp[2] * a + dp[2] * invA + 127) / 255);
                            dp[3] = 255;
                        }
                        sp += 4;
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

    private bool EnsureLargeGpuTexture(WindowSession ws, uint w, uint h)
    {
        if (ws.LargeGpuTex != IntPtr.Zero && ws.LargeGpuW == w && ws.LargeGpuH == h)
            return true;

        SafeRelease(ref ws.LargeGpuTex);
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = w,
            Height = h,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleCount = 1,
            SampleQuality = 0,
            Usage = D3D11_USAGE_DEFAULT,
            BindFlags = 0,
            CPUAccessFlags = 0,
            MiscFlags = 0
        };
        if (((delegate* unmanaged[Stdcall]<IntPtr, ref D3D11_TEXTURE2D_DESC, IntPtr, out IntPtr, int>)GetVtbl(_d3dDevice, 5))(_d3dDevice, ref desc, IntPtr.Zero, out IntPtr tex) < 0 || tex == IntPtr.Zero)
            return false;

        ws.LargeGpuTex = tex;
        ws.LargeGpuW = w;
        ws.LargeGpuH = h;
        return true;
    }

    private bool UpdateSrgbCropFromGpu(
        WindowSession ws,
        IntPtr gpuTex,
        uint texW,
        uint texH,
        int reqX,
        int reqY,
        int reqW,
        int reqH,
        int pad,
        float[] normLinearLut,
        byte[] srgbFastLut,
        byte[] linearToSrgb4096Lut)
    {
        int x0 = Math.Clamp(reqX - pad, 0, (int)texW);
        int y0 = Math.Clamp(reqY - pad, 0, (int)texH);
        int x1 = Math.Clamp(reqX + reqW + pad, x0, (int)texW);
        int y1 = Math.Clamp(reqY + reqH + pad, y0, (int)texH);
        int iw = x1 - x0;
        int ih = y1 - y0;
        if (iw <= 0 || ih <= 0) return false;
        _lastReadbackMs = _clock.ElapsedMilliseconds;
        if (!EnsureStagingTexture((uint)iw, (uint)ih))
            return false;

        var box = new D3D11_BOX { left = (uint)x0, top = (uint)y0, front = 0, right = (uint)x1, bottom = (uint)y1, back = 1 };
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11_BOX*, void>)GetVtbl(_d3dContext, 46))(
            _d3dContext, _stagingTex, 0, 0, 0, 0, gpuTex, 0, &box);

        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, out D3D11_MAPPED_SUBRESOURCE, int>)GetVtbl(_d3dContext, 14))(
            _d3dContext, _stagingTex, 0, D3D11_MAP_READ, 0, out D3D11_MAPPED_SUBRESOURCE mapped) < 0 || mapped.pData == IntPtr.Zero)
            return false;

        try
        {
            int dstStride = iw * 4;
            int needed = dstStride * ih;
            if (ws.SrgbCache.Length < needed)
                ws.SrgbCache = new byte[needed];

            int srcStride = (int)mapped.RowPitch;
            bool interiorOpaque = true;
            const ushort HalfOneThreshold = 0x3BEC; // ~0.99f in IEEE FP16

            fixed (byte* dstBase = ws.SrgbCache)
            fixed (float* linPtr = normLinearLut)
            fixed (byte* fastPtr = srgbFastLut)
            fixed (byte* toSrgbPtr = linearToSrgb4096Lut)
            {
                byte* srcBase = (byte*)mapped.pData;
                for (int row = 0; row < ih; row++)
                {
                    int winY = y0 + row;
                    ushort* sp = (ushort*)(srcBase + (long)row * srcStride);
                    byte* dp = dstBase + (long)row * dstStride;
                    bool isInteriorRow = winY >= 12 && winY < (int)texH - 12;

                    for (int col = 0; col < iw; col++)
                    {
                        ushort hr = sp[0], hg = sp[1], hb = sp[2], ha = sp[3];
                        sp += 4;

                        if (ha >= HalfOneThreshold && ha < 0x8000)
                        {
                            float rf = linPtr[hr], gf = linPtr[hg], bf = linPtr[hb];
                            float maxC = rf > gf ? (rf > bf ? rf : bf) : (gf > bf ? gf : bf);
                            if (maxC <= 1.0f)
                            {
                                dp[0] = fastPtr[hb];
                                dp[1] = fastPtr[hg];
                                dp[2] = fastPtr[hr];
                            }
                            else
                            {
                                float inv = 4095.0f / maxC;
                                dp[0] = toSrgbPtr[Math.Clamp((int)(bf * inv + 0.5f), 0, 4095)];
                                dp[1] = toSrgbPtr[Math.Clamp((int)(gf * inv + 0.5f), 0, 4095)];
                                dp[2] = toSrgbPtr[Math.Clamp((int)(rf * inv + 0.5f), 0, 4095)];
                            }
                            dp[3] = 255;
                        }
                        else
                        {
                            int winX = x0 + col;
                            if (isInteriorRow && winX >= 12 && winX < (int)texW - 12)
                                interiorOpaque = false;

                            float alpha = (float)BitConverter.UInt16BitsToHalf(ha);
                            if (alpha <= 0.005f)
                            {
                                dp[0] = 0; dp[1] = 0; dp[2] = 0; dp[3] = 0;
                            }
                            else
                            {
                                float a = Math.Clamp(alpha, 0.005f, 1.0f);
                                float invAlpha = 1.0f / a;
                                float rf = linPtr[hr] * invAlpha;
                                float gf = linPtr[hg] * invAlpha;
                                float bf = linPtr[hb] * invAlpha;
                                float maxC = rf > gf ? (rf > bf ? rf : bf) : (gf > bf ? gf : bf);
                                float scale = maxC > 1.0f ? (4095.0f / maxC) : 4095.0f;
                                dp[0] = toSrgbPtr[Math.Clamp((int)(bf * scale + 0.5f), 0, 4095)];
                                dp[1] = toSrgbPtr[Math.Clamp((int)(gf * scale + 0.5f), 0, 4095)];
                                dp[2] = toSrgbPtr[Math.Clamp((int)(rf * scale + 0.5f), 0, 4095)];
                                dp[3] = (byte)Math.Clamp((int)(a * 255.0f + 0.5f), 1, 254);
                            }
                        }
                        dp += 4;
                    }
                }
            }

            ws.SrgbOffX = x0;
            ws.SrgbOffY = y0;
            ws.SrgbW = iw;
            ws.SrgbH = ih;
            ws.SrgbIsFullWindow = (x0 == 0 && y0 == 0 && iw == (int)texW && ih == (int)texH);
            ws.InteriorAllOpaque = interiorOpaque;
            ws.SrgbValid = true;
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
        while (_sessions.Count >= SessionLimit)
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
            if (oldestKey == IntPtr.Zero) break;
            RemoveSession(oldestKey);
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
            _framePoolStatics2, _winrtDevice, DirectXPixelFormat_R16G16B16A16Float, FramePoolBufferCount, size, out IntPtr framePool);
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

    private void ReleaseReadback()
    {
        SafeRelease(ref _stagingTex);
        _stagingW = _stagingH = 0;
    }

    public void ReleaseDeviceResources()
    {
        foreach (var s in _sessions.Values) s.Dispose();
        _sessions.Clear();
        ReleaseReadback();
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
