using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;

namespace GlassNote.Services;

/// <summary>
/// Dual-purpose DXGI 1.5 / 1.2 Desktop Duplication engine:
/// 1) Zero-CPU kernel-event dirty-region radar (sleeps inside DWM until desktop presents).
/// 2) Native 16-bit HDR (DXGI_FORMAT_R16G16B16A16_FLOAT) + SDR (BGRA8) capturer for all pixels
///    OUTSIDE tracked GlassNote windows — never captures GlassNote itself (0 WDA_EXCLUDEFROMCAPTURE!),
///    and applies Hue-Preserving HDR Normalization so super-white HDR skies &amp; highlights retain
///    their true hue (deep blue stays deep blue, never clipping to neon cyan!) while SDR pixels stay 1:1.
/// </summary>
internal sealed unsafe class DxgiDesktopCapturer : IDisposable
{
    private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid IID_IDXGIOutput5 = new("80a07424-ab52-42eb-833c-0c42fd282d98");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    private const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);

    private const uint D3D_DRIVER_TYPE_UNKNOWN = 0;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_CPU_ACCESS_READ = 0x20000;
    private const uint D3D11_MAP_READ = 1;
    private const uint DXGI_FORMAT_R16G16B16A16_FLOAT = 10;
    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        uint driverType,
        IntPtr software,
        uint flags,
        uint* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out uint pFeatureLevel,
        out IntPtr ppImmediateContext);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_OUTPUT_DESC
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public Win32Interop.RECT DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public int PointerPosX;
        public int PointerPosY;
        public int PointerVisible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_BOX
    {
        public uint left;
        public uint top;
        public uint front;
        public uint right;
        public uint bottom;
        public uint back;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_MOVE_RECT
    {
        public Win32Interop.POINT SourcePoint;
        public Win32Interop.RECT DestinationRect;
    }

    private sealed class OutputSlot : IDisposable
    {
        public IntPtr Device;
        public IntPtr Context;
        public bool OwnsDevice;
        public IntPtr Duplication;
        public IntPtr StagingTexture;
        public uint StagingFormat;
        public uint StagingWidth;
        public uint StagingHeight;
        public long LastReadbackMs;
        public Win32Interop.RECT Bounds;
        public float[]? Fp16ToNormLinearLut;
        public byte[]? Fp16ToSrgbFastLut;
        public bool HasCapturedOnce;
        public int Width => Bounds.Width;
        public int Height => Bounds.Height;

        public void Dispose()
        {
            SafeRelease(ref StagingTexture);
            SafeRelease(ref Duplication);
            if (OwnsDevice)
            {
                SafeRelease(ref Context);
                SafeRelease(ref Device);
            }
            else
            {
                Context = IntPtr.Zero;
                Device = IntPtr.Zero;
            }
        }
    }

    private static readonly byte[] LinearToSrgb4096Lut = BuildLinearToSrgb4096Lut();

    private readonly List<OutputSlot> _outputs = new();
    private Win32Interop.RECT[] _dirtyRectScratch = new Win32Interop.RECT[64];
    private DXGI_OUTDUPL_MOVE_RECT[] _moveRectScratch = new DXGI_OUTDUPL_MOVE_RECT[32];
    private bool _disposed;

    public bool IsAvailable => _outputs.Count > 0;
    public bool HasHdrOutput { get; private set; }

    /// <summary>
    /// Exposes the primary D3D11 device, context, and calibrated FP16 LUTs so WgcWindowCapturer
    /// shares the EXACT same GPU device and 100% identical hue-preserving tone-mapping pipeline!
    /// </summary>
    public bool TryGetPrimaryHdrPipeline(
        out IntPtr device,
        out IntPtr context,
        out float[] normLinearLut,
        out byte[] srgbFastLut,
        out byte[] linearToSrgb4096Lut)
    {
        if (!_disposed && _outputs.Count > 0)
        {
            var primary = _outputs[0];
            if (primary.Device != IntPtr.Zero && primary.Context != IntPtr.Zero &&
                primary.Fp16ToNormLinearLut is not null && primary.Fp16ToSrgbFastLut is not null)
            {
                device = primary.Device;
                context = primary.Context;
                normLinearLut = primary.Fp16ToNormLinearLut;
                srgbFastLut = primary.Fp16ToSrgbFastLut;
                linearToSrgb4096Lut = LinearToSrgb4096Lut;
                return true;
            }
        }
        device = IntPtr.Zero;
        context = IntPtr.Zero;
        normLinearLut = Array.Empty<float>();
        srgbFastLut = Array.Empty<byte>();
        linearToSrgb4096Lut = LinearToSrgb4096Lut;
        return false;
    }

    public bool Initialize()
    {
        ReleaseOutputs();
        HasHdrOutput = false;

        Guid factoryIid = IID_IDXGIFactory1;
        if (CreateDXGIFactory1(ref factoryIid, out IntPtr factory) < 0 || factory == IntPtr.Zero)
            return false;

        try
        {
            uint adapterIdx = 0;
            while (true)
            {
                var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtbl(factory, 12);
                int hrAdapter = enumAdapters1(factory, adapterIdx++, out IntPtr adapter);
                if (hrAdapter == DXGI_ERROR_NOT_FOUND || hrAdapter < 0 || adapter == IntPtr.Zero)
                    break;

                try
                {
                    TryAddOutputsForAdapter(adapter);
                }
                finally
                {
                    SafeRelease(ref adapter);
                }
            }
        }
        finally
        {
            SafeRelease(ref factory);
        }

        return _outputs.Count > 0;
    }

    private void TryAddOutputsForAdapter(IntPtr adapter)
    {
        uint* levels = stackalloc uint[] { 0xb100, 0xb000, 0xa100, 0xa000 };
        uint* supportedFormats = stackalloc uint[] { DXGI_FORMAT_R16G16B16A16_FLOAT, DXGI_FORMAT_B8G8R8A8_UNORM };

        // Share ONE ID3D11Device across all outputs on the same adapter (saves ~20MB RAM per extra monitor!)
        IntPtr sharedDevice = IntPtr.Zero;
        IntPtr sharedContext = IntPtr.Zero;
        bool sharedDeviceOwnedBySlot = false;

        var enumOutputs = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtbl(adapter, 7);
        uint outIdx = 0;
        while (true)
        {
            int hrOut = enumOutputs(adapter, outIdx++, out IntPtr output);
            if (hrOut == DXGI_ERROR_NOT_FOUND || hrOut < 0 || output == IntPtr.Zero)
                break;

            try
            {
                var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, out DXGI_OUTPUT_DESC, int>)GetVtbl(output, 7);
                if (getDesc(output, out DXGI_OUTPUT_DESC desc) < 0 || desc.AttachedToDesktop == 0)
                    continue;
                if (desc.DesktopCoordinates.Width <= 0 || desc.DesktopCoordinates.Height <= 0)
                    continue;

                if (sharedDevice == IntPtr.Zero)
                {
                    int hrDev = D3D11CreateDevice(
                        adapter,
                        D3D_DRIVER_TYPE_UNKNOWN,
                        IntPtr.Zero,
                        D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                        levels,
                        4,
                        D3D11_SDK_VERSION,
                        out sharedDevice,
                        out _,
                        out sharedContext);

                    if (hrDev < 0 || sharedDevice == IntPtr.Zero || sharedContext == IntPtr.Zero)
                    {
                        SafeRelease(ref sharedContext);
                        SafeRelease(ref sharedDevice);
                        break;
                    }
                }

                IntPtr duplication = IntPtr.Zero;
                var qi = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(output, 0);

                Guid out5Iid = IID_IDXGIOutput5;
                if (qi(output, ref out5Iid, out IntPtr output5) >= 0 && output5 != IntPtr.Zero)
                {
                    try
                    {
                        var dup1 = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint*, out IntPtr, int>)GetVtbl(output5, 26);
                        dup1(output5, sharedDevice, 0, 2, supportedFormats, out duplication);
                    }
                    finally
                    {
                        SafeRelease(ref output5);
                    }
                }

                if (duplication == IntPtr.Zero)
                {
                    Guid out1Iid = IID_IDXGIOutput1;
                    if (qi(output, ref out1Iid, out IntPtr output1) >= 0 && output1 != IntPtr.Zero)
                    {
                        try
                        {
                            var dup0 = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)GetVtbl(output1, 22);
                            dup0(output1, sharedDevice, out duplication);
                        }
                        finally
                        {
                            SafeRelease(ref output1);
                        }
                    }
                }

                if (duplication == IntPtr.Zero)
                    continue;

                float sdrWhiteScale = Win32Interop.GetMonitorSdrWhiteScale(desc.DeviceName);
                BuildFp16Luts(sdrWhiteScale, out float[] normLinLut, out byte[] srgbFastLut);
                bool ownsDevice = !sharedDeviceOwnedBySlot;
                sharedDeviceOwnedBySlot = true;
                _outputs.Add(new OutputSlot
                {
                    Device = sharedDevice,
                    Context = sharedContext,
                    OwnsDevice = ownsDevice,
                    Duplication = duplication,
                    Bounds = desc.DesktopCoordinates,
                    Fp16ToNormLinearLut = normLinLut,
                    Fp16ToSrgbFastLut = srgbFastLut
                });
            }
            finally
            {
                SafeRelease(ref output);
            }
        }

        if (!sharedDeviceOwnedBySlot)
        {
            SafeRelease(ref sharedContext);
            SafeRelease(ref sharedDevice);
        }
    }

    // Called only on the capture thread, between acquired frames.
    internal bool PollViewport(PixelRect rect, uint timeoutMs, out bool lost)
    {
        return TryAcquireAndUpdateOutsideNotes(Array.Empty<byte>(), rect.X, rect.Y, rect.Width, rect.Height,
            timeoutMs, false, Array.Empty<PixelRect>(), null, out _, out _, out _, out lost, out _,
            metadataOnly: true);
    }

    internal void ReleaseIdleReadbacks(long idleMs)
    {
        long now = Environment.TickCount64;
        foreach (var slot in _outputs)
            if (slot.StagingTexture != IntPtr.Zero && now - slot.LastReadbackMs >= idleMs)
                SafeRelease(ref slot.StagingTexture);
    }

    private static bool EnsureStagingTexture(OutputSlot slot, uint width, uint height, uint format)
    {
        if (slot.StagingTexture != IntPtr.Zero &&
            slot.StagingFormat == format &&
            slot.StagingWidth == width &&
            slot.StagingHeight == height)
            return true;

        SafeRelease(ref slot.StagingTexture);
        var texDesc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleCount = 1,
            SampleQuality = 0,
            Usage = D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = D3D11_CPU_ACCESS_READ,
            MiscFlags = 0
        };

        var createTex2D = (delegate* unmanaged[Stdcall]<IntPtr, ref D3D11_TEXTURE2D_DESC, IntPtr, out IntPtr, int>)GetVtbl(slot.Device, 5);
        if (createTex2D(slot.Device, ref texDesc, IntPtr.Zero, out IntPtr staging) < 0 || staging == IntPtr.Zero)
            return false;

        slot.StagingTexture = staging;
        slot.StagingFormat = format;
        slot.StagingWidth = width;
        slot.StagingHeight = height;
        return true;
    }

    /// <summary>
    /// Waits in the DWM kernel (0.0% CPU while static) for a desktop present:
    /// - Returns the full dirty physical-screen rect so Mag can update inside note bounds if needed.
    /// - Copies and hue-preserving HDR tone-maps all dirty pixels STRICTLY OUTSIDE <paramref name="excludeScreenRects"/>
    ///   directly into <paramref name="targetBuffer"/>, guaranteeing 0 self-capture recursion AND true HDR color!
    /// </summary>
    public bool TryAcquireAndUpdateOutsideNotes(
        byte[] targetBuffer,
        int virtualLeft,
        int virtualTop,
        int virtualWidth,
        int virtualHeight,
        uint timeoutMs,
        bool forceFullFrame,
        PixelRect[] excludeScreenRects,
        object? bufferWriteLock,
        out PixelRect dirtyScreenRect,
        out bool outsidePixelsWritten,
        out PixelRect outsideWrittenLocalRect,
        out bool accessLost,
        out bool outsideCopyDeferred,
        Func<bool>? shouldAbortWrite = null,
        bool deferOutsideCopyWhenNoteDirty = false,
        bool metadataOnly = false)
    {
        dirtyScreenRect = default;
        outsidePixelsWritten = false;
        outsideWrittenLocalRect = default;
        accessLost = false;
        outsideCopyDeferred = false;
        if (_disposed || _outputs.Count == 0) return false;

        bool anyDirty = false;
        int dL = int.MaxValue, dT = int.MaxValue, dR = int.MinValue, dB = int.MinValue;
        int wL = int.MaxValue, wT = int.MaxValue, wR = int.MinValue, wB = int.MinValue;
        uint perOutputTimeout = _outputs.Count == 1 ? timeoutMs : Math.Max(8u, timeoutMs / (uint)_outputs.Count);

        foreach (var slot in _outputs)
        {
            var acquire = (delegate* unmanaged[Stdcall]<IntPtr, uint, out DXGI_OUTDUPL_FRAME_INFO, out IntPtr, int>)GetVtbl(slot.Duplication, 8);
            int hr = acquire(slot.Duplication, perOutputTimeout, out DXGI_OUTDUPL_FRAME_INFO frameInfo, out IntPtr resource);

            if (hr == DXGI_ERROR_WAIT_TIMEOUT)
                continue;

            // Treat ACCESS_LOST, E_ACCESSDENIED (lock/UAC), INVALID_CALL, etc. as session lost so we never hot-spin!
            if (hr < 0)
            {
                accessLost = true;
                return false;
            }

            if (resource == IntPtr.Zero)
            {
                // Still must ReleaseFrame whenever AcquireNextFrame returned S_OK!
                var releaseEmpty = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(slot.Duplication, 14);
                releaseEmpty(slot.Duplication);
                continue;
            }

            try
            {
                if (frameInfo.LastPresentTime == 0 && frameInfo.AccumulatedFrames == 0)
                    continue;
                if (shouldAbortWrite is not null && shouldAbortWrite())
                    continue;

                Guid texIid = IID_ID3D11Texture2D;
                var qi = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(resource, 0);
                if (qi(resource, ref texIid, out IntPtr gpuTex) < 0 || gpuTex == IntPtr.Zero)
                    continue;

                try
                {
                    var getTexDesc = (delegate* unmanaged[Stdcall]<IntPtr, out D3D11_TEXTURE2D_DESC, void>)GetVtbl(gpuTex, 10);
                    getTexDesc(gpuTex, out D3D11_TEXTURE2D_DESC tdesc);

                    bool isFp16 = tdesc.Format == DXGI_FORMAT_R16G16B16A16_FLOAT;
                    if (isFp16) HasHdrOutput = true;

                    int rx0 = 0, ry0 = 0, rx1 = (int)tdesc.Width, ry1 = (int)tdesc.Height;
                    if (!forceFullFrame && (metadataOnly || slot.HasCapturedOnce) && (metadataOnly || frameInfo.RectsCoalesced == 0) && frameInfo.TotalMetadataBufferSize > 0)
                    {
                        if (TryGetOutputDirtyBounds(slot.Duplication, (int)tdesc.Width, (int)tdesc.Height,
                            out int dl, out int dt, out int dr, out int db,
                            metadataOnly ? new PixelRect(virtualLeft - slot.Bounds.Left, virtualTop - slot.Bounds.Top,
                                virtualWidth, virtualHeight) : null))
                        {
                            rx0 = dl; ry0 = dt; rx1 = dr; ry1 = db;
                        }
                    }

                    // Clip in output coordinates before staging. On a full desktop
                    // these bounds are unchanged, including negative monitor origins.
                    rx0 = Math.Max(rx0, virtualLeft - slot.Bounds.Left);
                    ry0 = Math.Max(ry0, virtualTop - slot.Bounds.Top);
                    rx1 = Math.Min(rx1, virtualLeft + virtualWidth - slot.Bounds.Left);
                    ry1 = Math.Min(ry1, virtualTop + virtualHeight - slot.Bounds.Top);
                    if (rx1 <= rx0 || ry1 <= ry0)
                        continue;

                    int sx0 = slot.Bounds.Left + rx0;
                    int sy0 = slot.Bounds.Top + ry0;
                    int sx1 = slot.Bounds.Left + rx1;
                    int sy1 = slot.Bounds.Top + ry1;
                    anyDirty = true;
                    if (sx0 < dL) dL = sx0;
                    if (sy0 < dT) dT = sy0;
                    if (sx1 > dR) dR = sx1;
                    if (sy1 > dB) dB = sy1;
                    if (metadataOnly) continue;

                    // 144Hz WGC fast-path: when a dirty rect intersects a pinned note on HDR displays,
                    // skip copying 3M+ pixels outside the note so WGC updates the note inside <1ms!
                    if (deferOutsideCopyWhenNoteDirty && slot.HasCapturedOnce && !forceFullFrame)
                    {
                        bool hitsNote = false;
                        for (int k = 0; k < excludeScreenRects.Length; k++)
                        {
                            var ex = excludeScreenRects[k];
                            if (sx0 < ex.Right && sx1 > ex.X && sy0 < ex.Bottom && sy1 > ex.Y)
                            {
                                hitsNote = true;
                                break;
                            }
                        }
                        if (hitsNote)
                        {
                            outsideCopyDeferred = true;
                            continue;
                        }
                    }

                    // If the dirty rect lies 100% INSIDE a single excluded note window, skip GPU staging copy entirely!
                    bool fullyCoveredByNote = false;
                    for (int k = 0; k < excludeScreenRects.Length; k++)
                    {
                        var ex = excludeScreenRects[k];
                        if (sx0 >= ex.X && sy0 >= ex.Y && sx1 <= ex.Right && sy1 <= ex.Bottom)
                        {
                            fullyCoveredByNote = true;
                            break;
                        }
                    }

                    if (fullyCoveredByNote && slot.HasCapturedOnce && !forceFullFrame)
                        continue;

                    // Reuse one strip per output. Keep native X coordinates and rebase
                    // only Y, so arbitrary dirty boxes and monitor offsets remain exact.
                    slot.LastReadbackMs = Environment.TickCount64;
                    uint stripHeight = Math.Min(512u, tdesc.Height);
                    if (!EnsureStagingTexture(slot, tdesc.Width, stripHeight, tdesc.Format))
                        continue;

                    var copy = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11_BOX*, void>)GetVtbl(slot.Context, 46);
                    var map = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, out D3D11_MAPPED_SUBRESOURCE, int>)GetVtbl(slot.Context, 14);
                    var unmap = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)GetVtbl(slot.Context, 15);
                    bool wrote = false;
                    // Publish the entire region together, including at drag start.
                    lock (bufferWriteLock ?? slot)
                    {
                        if (shouldAbortWrite?.Invoke() == true) continue;
                        for (int y = ry0; y < ry1; y += (int)stripHeight)
                        {
                            int end = Math.Min(ry1, y + (int)stripHeight);
                            var box = new D3D11_BOX
                            {
                                left = (uint)rx0, top = (uint)y, right = (uint)rx1, bottom = (uint)end, back = 1
                            };
                            copy(slot.Context, slot.StagingTexture, 0, (uint)rx0, 0, 0, gpuTex, 0, &box);
                            if (map(slot.Context, slot.StagingTexture, 0, D3D11_MAP_READ, 0, out D3D11_MAPPED_SUBRESOURCE mapped) < 0)
                            {
                                slot.HasCapturedOnce = false;
                                accessLost = true;
                                return false;
                            }
                            try
                            {
                                wrote |= isFp16
                                    ? BlitFp16HuePreservingOutsideExcludes(slot, mapped, targetBuffer, virtualLeft, virtualTop, virtualWidth, virtualHeight, rx0, y, rx1, end, excludeScreenRects)
                                    : BlitBgra8OutsideExcludes(slot, mapped, targetBuffer, virtualLeft, virtualTop, virtualWidth, virtualHeight, rx0, y, rx1, end, excludeScreenRects);
                            }
                            finally { unmap(slot.Context, slot.StagingTexture, 0); }
                        }
                        slot.HasCapturedOnce = true;
                    }
                    if (wrote)
                    {
                        outsidePixelsWritten = true;
                        int vx0 = Math.Clamp(slot.Bounds.Left - virtualLeft + rx0, 0, virtualWidth);
                        int vy0 = Math.Clamp(slot.Bounds.Top - virtualTop + ry0, 0, virtualHeight);
                        int vx1 = Math.Clamp(slot.Bounds.Left - virtualLeft + rx1, 0, virtualWidth);
                        int vy1 = Math.Clamp(slot.Bounds.Top - virtualTop + ry1, 0, virtualHeight);
                        if (vx0 < wL) wL = vx0;
                        if (vy0 < wT) wT = vy0;
                        if (vx1 > wR) wR = vx1;
                        if (vy1 > wB) wB = vy1;
                    }
                }
                finally
                {
                    SafeRelease(ref gpuTex);
                }
            }
            finally
            {
                SafeRelease(ref resource);
                var releaseFrame = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(slot.Duplication, 14);
                releaseFrame(slot.Duplication);
            }
        }

        if (outsidePixelsWritten && wR > wL && wB > wT)
            outsideWrittenLocalRect = new PixelRect(wL, wT, wR - wL, wB - wT);

        if (anyDirty && dR > dL && dB > dT)
        {
            dirtyScreenRect = new PixelRect(dL, dT, dR - dL, dB - dT);
            return true;
        }
        return false;
    }

    private static bool BlitFp16HuePreservingOutsideExcludes(
        OutputSlot slot,
        D3D11_MAPPED_SUBRESOURCE mapped,
        byte[] dstBuffer,
        int vLeft,
        int vTop,
        int vWidth,
        int vHeight,
        int rx0,
        int ry0,
        int rx1,
        int ry1,
        PixelRect[] excludeScreenRects)
    {
        float[] linLut = slot.Fp16ToNormLinearLut!;
        byte[] srgbFast = slot.Fp16ToSrgbFastLut!;
        byte[] linToSrgb = LinearToSrgb4096Lut;

        int baseDstX = slot.Bounds.Left - vLeft;
        int baseDstY = slot.Bounds.Top - vTop;
        int x0 = Math.Max(rx0, -baseDstX);
        int y0 = Math.Max(ry0, -baseDstY);
        int x1 = Math.Min(rx1, vWidth - baseDstX);
        int y1 = Math.Min(ry1, vHeight - baseDstY);
        if (x1 <= x0 || y1 <= y0) return false;

        int srcStride = (int)mapped.RowPitch;
        int dstStride = vWidth * 4;
        int exCount = excludeScreenRects.Length;
        bool anyWritten = false;

        // Pre-convert exclude rects into output-local coordinates for ultra-fast row clipping
        int exCap = Math.Max(1, exCount);
        Span<int> exL = exCap <= 32 ? stackalloc int[exCap] : new int[exCap];
        Span<int> exT = exCap <= 32 ? stackalloc int[exCap] : new int[exCap];
        Span<int> exR = exCap <= 32 ? stackalloc int[exCap] : new int[exCap];
        Span<int> exB = exCap <= 32 ? stackalloc int[exCap] : new int[exCap];
        int activeEx = 0;
        for (int k = 0; k < exCount; k++)
        {
            int l = excludeScreenRects[k].X - slot.Bounds.Left;
            int t = excludeScreenRects[k].Y - slot.Bounds.Top;
            int r = excludeScreenRects[k].Right - slot.Bounds.Left;
            int b = excludeScreenRects[k].Bottom - slot.Bounds.Top;
            if (r > x0 && l < x1 && b > y0 && t < y1)
            {
                exL[activeEx] = l;
                exT[activeEx] = t;
                exR[activeEx] = r;
                exB[activeEx] = b;
                activeEx++;
            }
        }

        fixed (byte* dstBase = dstBuffer)
        fixed (float* linPtr = linLut)
        fixed (byte* fastPtr = srgbFast)
        fixed (byte* toSrgbPtr = linToSrgb)
        {
            byte* srcBase = (byte*)mapped.pData;

            for (int row = y0; row < y1; row++)
            {
                ushort* sRow = (ushort*)(srcBase + (long)(row - ry0) * srcStride);
                uint* dRow = (uint*)(dstBase + (long)(baseDstY + row) * dstStride + baseDstX * 4);

                // Fast check if this row hits any excluded note window
                bool rowHasExclude = false;
                for (int k = 0; k < activeEx; k++)
                {
                    if (row >= exT[k] && row < exB[k])
                    {
                        rowHasExclude = true;
                        break;
                    }
                }

                if (!rowHasExclude)
                {
                    anyWritten = true;
                    ushort* sp = sRow + x0 * 4;
                    uint* dp = dRow + x0;
                    int count = x1 - x0;
                    for (int i = 0; i < count; i++)
                    {
                        ushort hr = sp[0], hg = sp[1], hb = sp[2];
                        float rf = linPtr[hr], gf = linPtr[hg], bf = linPtr[hb];
                        float maxC = rf > gf ? (rf > bf ? rf : bf) : (gf > bf ? gf : bf);
                        if (maxC <= 1.0f)
                        {
                            dp[i] = fastPtr[hb] | ((uint)fastPtr[hg] << 8) | ((uint)fastPtr[hr] << 16) | 0xFF000000u;
                        }
                        else
                        {
                            // Hue-preserving HDR normalization: preserves exact R:G:B ratio so deep HDR blue stays deep blue!
                            float inv = 4095.0f / maxC;
                            uint rb = toSrgbPtr[(int)(rf * inv + 0.5f)];
                            uint gb = toSrgbPtr[(int)(gf * inv + 0.5f)];
                            uint bb = toSrgbPtr[(int)(bf * inv + 0.5f)];
                            dp[i] = bb | (gb << 8) | (rb << 16) | 0xFF000000u;
                        }
                        sp += 4;
                    }
                }
                else
                {
                    for (int col = x0; col < x1; col++)
                    {
                        bool skip = false;
                        for (int k = 0; k < activeEx; k++)
                        {
                            if (row >= exT[k] && row < exB[k] && col >= exL[k] && col < exR[k])
                            {
                                col = Math.Min(x1, exR[k]) - 1;
                                skip = true;
                                break;
                            }
                        }
                        if (skip) continue;

                        anyWritten = true;
                        ushort* sp = sRow + col * 4;
                        ushort hr = sp[0], hg = sp[1], hb = sp[2];
                        float rf = linPtr[hr], gf = linPtr[hg], bf = linPtr[hb];
                        float maxC = rf > gf ? (rf > bf ? rf : bf) : (gf > bf ? gf : bf);
                        if (maxC <= 1.0f)
                        {
                            dRow[col] = fastPtr[hb] | ((uint)fastPtr[hg] << 8) | ((uint)fastPtr[hr] << 16) | 0xFF000000u;
                        }
                        else
                        {
                            float inv = 4095.0f / maxC;
                            uint rb = toSrgbPtr[(int)(rf * inv + 0.5f)];
                            uint gb = toSrgbPtr[(int)(gf * inv + 0.5f)];
                            uint bb = toSrgbPtr[(int)(bf * inv + 0.5f)];
                            dRow[col] = bb | (gb << 8) | (rb << 16) | 0xFF000000u;
                        }
                    }
                }
            }
        }

        return anyWritten;
    }

    private static bool BlitBgra8OutsideExcludes(
        OutputSlot slot,
        D3D11_MAPPED_SUBRESOURCE mapped,
        byte[] dstBuffer,
        int vLeft,
        int vTop,
        int vWidth,
        int vHeight,
        int rx0,
        int ry0,
        int rx1,
        int ry1,
        PixelRect[] excludeScreenRects)
    {
        int baseDstX = slot.Bounds.Left - vLeft;
        int baseDstY = slot.Bounds.Top - vTop;
        int x0 = Math.Max(rx0, -baseDstX);
        int y0 = Math.Max(ry0, -baseDstY);
        int x1 = Math.Min(rx1, vWidth - baseDstX);
        int y1 = Math.Min(ry1, vHeight - baseDstY);
        if (x1 <= x0 || y1 <= y0) return false;

        int srcStride = (int)mapped.RowPitch;
        int dstStride = vWidth * 4;
        int exCount = excludeScreenRects.Length;
        bool anyWritten = false;

        int exCap = Math.Max(1, exCount);
        Span<int> exL = exCap <= 32 ? stackalloc int[exCap] : new int[exCap];
        Span<int> exT = exCap <= 32 ? stackalloc int[exCap] : new int[exCap];
        Span<int> exR = exCap <= 32 ? stackalloc int[exCap] : new int[exCap];
        Span<int> exB = exCap <= 32 ? stackalloc int[exCap] : new int[exCap];
        int activeEx = 0;
        for (int k = 0; k < exCount; k++)
        {
            int l = excludeScreenRects[k].X - slot.Bounds.Left;
            int t = excludeScreenRects[k].Y - slot.Bounds.Top;
            int r = excludeScreenRects[k].Right - slot.Bounds.Left;
            int b = excludeScreenRects[k].Bottom - slot.Bounds.Top;
            if (r > x0 && l < x1 && b > y0 && t < y1)
            {
                exL[activeEx] = l;
                exT[activeEx] = t;
                exR[activeEx] = r;
                exB[activeEx] = b;
                activeEx++;
            }
        }

        fixed (byte* dstBase = dstBuffer)
        {
            byte* srcBase = (byte*)mapped.pData;
            for (int row = y0; row < y1; row++)
            {
                byte* sRow = srcBase + (long)(row - ry0) * srcStride;
                byte* dRow = dstBase + (long)(baseDstY + row) * dstStride + baseDstX * 4;

                bool rowHasExclude = false;
                for (int k = 0; k < activeEx; k++)
                {
                    if (row >= exT[k] && row < exB[k]) { rowHasExclude = true; break; }
                }

                if (!rowHasExclude)
                {
                    anyWritten = true;
                    Win32Interop.CopyWithOpaqueAlpha(sRow + x0 * 4, dRow + x0 * 4, (x1 - x0) * 4);
                }
                else
                {
                    uint* s32 = (uint*)sRow;
                    uint* d32 = (uint*)dRow;
                    for (int col = x0; col < x1; col++)
                    {
                        bool skip = false;
                        for (int k = 0; k < activeEx; k++)
                        {
                            if (row >= exT[k] && row < exB[k] && col >= exL[k] && col < exR[k])
                            {
                                col = Math.Min(x1, exR[k]) - 1;
                                skip = true;
                                break;
                            }
                        }
                        if (skip) continue;
                        anyWritten = true;
                        d32[col] = s32[col] | 0xFF000000u;
                    }
                }
            }
        }
        return anyWritten;
    }

    private bool TryGetOutputDirtyBounds(IntPtr dup, int w, int h, out int l, out int t, out int r, out int b, PixelRect? filter = null)
    {
        l = int.MaxValue; t = int.MaxValue; r = int.MinValue; b = int.MinValue;
        bool hasAny = false;

        var getDirty = (delegate* unmanaged[Stdcall]<IntPtr, uint, Win32Interop.RECT*, out uint, int>)GetVtbl(dup, 9);
        uint bufBytes = (uint)(_dirtyRectScratch.Length * sizeof(Win32Interop.RECT));
        fixed (Win32Interop.RECT* ptr = _dirtyRectScratch)
        {
            int hr = getDirty(dup, bufBytes, ptr, out uint reqBytes);
            if (hr < 0 && reqBytes > bufBytes)
            {
                _dirtyRectScratch = new Win32Interop.RECT[reqBytes / sizeof(Win32Interop.RECT) + 8];
                bufBytes = (uint)(_dirtyRectScratch.Length * sizeof(Win32Interop.RECT));
                fixed (Win32Interop.RECT* ptr2 = _dirtyRectScratch)
                    hr = getDirty(dup, bufBytes, ptr2, out reqBytes);
            }

            if (hr < 0) return false;
            if (reqBytes > 0)
            {
                int count = (int)(reqBytes / sizeof(Win32Interop.RECT));
                for (int i = 0; i < count; i++)
                {
                    var rc = _dirtyRectScratch[i];
                    if (filter is { } target && !target.Intersects(new PixelRect(rc.Left, rc.Top, rc.Width, rc.Height)))
                        continue;
                    if (rc.Left < l) l = rc.Left;
                    if (rc.Top < t) t = rc.Top;
                    if (rc.Right > r) r = rc.Right;
                    if (rc.Bottom > b) b = rc.Bottom;
                    hasAny = true;
                }
            }
        }

        var getMove = (delegate* unmanaged[Stdcall]<IntPtr, uint, DXGI_OUTDUPL_MOVE_RECT*, out uint, int>)GetVtbl(dup, 10);
        uint moveBytes = (uint)(_moveRectScratch.Length * sizeof(DXGI_OUTDUPL_MOVE_RECT));
        fixed (DXGI_OUTDUPL_MOVE_RECT* mptr = _moveRectScratch)
        {
            int hrM = getMove(dup, moveBytes, mptr, out uint reqMove);
            if (hrM < 0 && reqMove > moveBytes)
            {
                _moveRectScratch = new DXGI_OUTDUPL_MOVE_RECT[reqMove / sizeof(DXGI_OUTDUPL_MOVE_RECT) + 8];
                moveBytes = (uint)(_moveRectScratch.Length * sizeof(DXGI_OUTDUPL_MOVE_RECT));
                fixed (DXGI_OUTDUPL_MOVE_RECT* mptr2 = _moveRectScratch)
                    hrM = getMove(dup, moveBytes, mptr2, out reqMove);
            }
            if (hrM < 0) return false;
            if (reqMove > 0)
            {
                int count = (int)(reqMove / sizeof(DXGI_OUTDUPL_MOVE_RECT));
                for (int i = 0; i < count; i++)
                {
                    var mv = _moveRectScratch[i];
                    var rc = mv.DestinationRect;
                    if (filter is { } target &&
                        !target.Intersects(new PixelRect(rc.Left, rc.Top, rc.Width, rc.Height)) &&
                        !target.Intersects(new PixelRect(mv.SourcePoint.X, mv.SourcePoint.Y, rc.Width, rc.Height)))
                        continue;
                    if (rc.Left < l) l = rc.Left;
                    if (rc.Top < t) t = rc.Top;
                    if (rc.Right > r) r = rc.Right;
                    if (rc.Bottom > b) b = rc.Bottom;

                    int srcL = mv.SourcePoint.X;
                    int srcT = mv.SourcePoint.Y;
                    int srcR = srcL + rc.Width;
                    int srcB = srcT + rc.Height;
                    if (srcL < l) l = srcL;
                    if (srcT < t) t = srcT;
                    if (srcR > r) r = srcR;
                    if (srcB > b) b = srcB;
                    hasAny = true;
                }
            }
        }

        // Distinguish valid metadata with no matching rectangles from a failed query.
        if (!hasAny) return filter.HasValue;
        l = Math.Clamp(l, 0, w);
        t = Math.Clamp(t, 0, h);
        r = Math.Clamp(r, l, w);
        b = Math.Clamp(b, t, h);
        return r > l && b > t;
    }

    private static void BuildFp16Luts(float sdrWhiteScale, out float[] normLinLut, out byte[] srgbFastLut)
    {
        float invWhite = 1.0f / Math.Clamp(sdrWhiteScale, 1.0f, 10.0f);
        normLinLut = new float[65536];
        srgbFastLut = new byte[65536];
        for (int i = 0; i < 65536; i++)
        {
            float lin = (float)BitConverter.UInt16BitsToHalf((ushort)i);
            if (float.IsNaN(lin) || float.IsInfinity(lin) || lin <= 0f)
            {
                normLinLut[i] = 0f;
                srgbFastLut[i] = 0;
                continue;
            }
            float v = lin * invWhite;
            normLinLut[i] = v;
            float clamped = v > 1.0f ? 1.0f : v;
            float srgb = clamped <= 0.0031308f
                ? 12.92f * clamped
                : 1.055f * MathF.Pow(clamped, 1.0f / 2.4f) - 0.055f;
            srgbFastLut[i] = (byte)(int)MathF.Round(Math.Clamp(srgb, 0f, 1f) * 255f);
        }
    }

    private static byte[] BuildLinearToSrgb4096Lut()
    {
        var lut = new byte[4096];
        for (int i = 0; i < 4096; i++)
        {
            float v = i / 4095.0f;
            float srgb = v <= 0.0031308f
                ? 12.92f * v
                : 1.055f * MathF.Pow(v, 1.0f / 2.4f) - 0.055f;
            lut[i] = (byte)(int)MathF.Round(Math.Clamp(srgb, 0f, 1f) * 255f);
        }
        return lut;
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
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVtbl(ptr, 2);
            release(ptr);
            ptr = IntPtr.Zero;
        }
    }

    private void ReleaseOutputs()
    {
        foreach (var o in _outputs) o.Dispose();
        _outputs.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseOutputs();
    }
}
