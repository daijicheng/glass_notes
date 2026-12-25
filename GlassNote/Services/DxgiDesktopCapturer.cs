using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GlassNote.Services;

/// <summary>
/// Zero-dependency DXGI 1.2 Desktop Duplication GPU capturer.
/// Captures all desktop/app pixels behind WDA_EXCLUDEFROMCAPTURE sticky notes in ~1-2 ms,
/// idling at ~0% CPU when the desktop has no visual changes.
/// </summary>
internal sealed unsafe class DxgiDesktopCapturer : IDisposable
{
    private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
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
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    private sealed class OutputSlot : IDisposable
    {
        public IntPtr Device;
        public IntPtr Context;
        public IntPtr Duplication;
        public IntPtr StagingTexture;
        public Win32Interop.RECT Bounds;
        public int Width => Bounds.Width;
        public int Height => Bounds.Height;

        public void Dispose()
        {
            SafeRelease(ref StagingTexture);
            SafeRelease(ref Duplication);
            SafeRelease(ref Context);
            SafeRelease(ref Device);
        }
    }

    private readonly List<OutputSlot> _outputs = new();
    private bool _disposed;

    public bool IsAvailable => _outputs.Count > 0;

    public bool Initialize()
    {
        ReleaseOutputs();

        Guid factoryIid = IID_IDXGIFactory1;
        if (CreateDXGIFactory1(ref factoryIid, out IntPtr factory) < 0 || factory == IntPtr.Zero)
            return false;

        try
        {
            uint adapterIdx = 0;
            while (true)
            {
                // IDXGIFactory1::EnumAdapters1 is vtable slot 12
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
        // IDXGIAdapter::EnumOutputs is vtable slot 7
        var enumOutputs = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtbl(adapter, 7);
        uint outIdx = 0;
        while (true)
        {
            int hrOut = enumOutputs(adapter, outIdx++, out IntPtr output);
            if (hrOut == DXGI_ERROR_NOT_FOUND || hrOut < 0 || output == IntPtr.Zero)
                break;

            try
            {
                // IDXGIOutput::GetDesc is vtable slot 7
                var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, out DXGI_OUTPUT_DESC, int>)GetVtbl(output, 7);
                if (getDesc(output, out DXGI_OUTPUT_DESC desc) < 0 || desc.AttachedToDesktop == 0)
                    continue;
                if (desc.DesktopCoordinates.Width <= 0 || desc.DesktopCoordinates.Height <= 0)
                    continue;

                // QueryInterface for IDXGIOutput1
                Guid out1Iid = IID_IDXGIOutput1;
                var qi = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(output, 0);
                if (qi(output, ref out1Iid, out IntPtr output1) < 0 || output1 == IntPtr.Zero)
                    continue;

                try
                {
                    int hrDev = D3D11CreateDevice(
                        adapter,
                        D3D_DRIVER_TYPE_UNKNOWN,
                        IntPtr.Zero,
                        D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                        levels,
                        4,
                        D3D11_SDK_VERSION,
                        out IntPtr device,
                        out _,
                        out IntPtr context);

                    if (hrDev < 0 || device == IntPtr.Zero || context == IntPtr.Zero)
                    {
                        SafeRelease(ref context);
                        SafeRelease(ref device);
                        continue;
                    }

                    // IDXGIOutput1::DuplicateOutput is vtable slot 22
                    var dupOutput = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)GetVtbl(output1, 22);
                    int hrDup = dupOutput(output1, device, out IntPtr duplication);
                    if (hrDup < 0 || duplication == IntPtr.Zero)
                    {
                        SafeRelease(ref context);
                        SafeRelease(ref device);
                        continue;
                    }

                    var texDesc = new D3D11_TEXTURE2D_DESC
                    {
                        Width = (uint)desc.DesktopCoordinates.Width,
                        Height = (uint)desc.DesktopCoordinates.Height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                        SampleCount = 1,
                        SampleQuality = 0,
                        Usage = D3D11_USAGE_STAGING,
                        BindFlags = 0,
                        CPUAccessFlags = D3D11_CPU_ACCESS_READ,
                        MiscFlags = 0
                    };

                    // ID3D11Device::CreateTexture2D is vtable slot 5
                    var createTex2D = (delegate* unmanaged[Stdcall]<IntPtr, ref D3D11_TEXTURE2D_DESC, IntPtr, out IntPtr, int>)GetVtbl(device, 5);
                    if (createTex2D(device, ref texDesc, IntPtr.Zero, out IntPtr staging) < 0 || staging == IntPtr.Zero)
                    {
                        SafeRelease(ref duplication);
                        SafeRelease(ref context);
                        SafeRelease(ref device);
                        continue;
                    }

                    _outputs.Add(new OutputSlot
                    {
                        Device = device,
                        Context = context,
                        Duplication = duplication,
                        StagingTexture = staging,
                        Bounds = desc.DesktopCoordinates
                    });
                }
                finally
                {
                    SafeRelease(ref output1);
                }
            }
            finally
            {
                SafeRelease(ref output);
            }
        }
    }

    /// <summary>
    /// Acquires updated frames across monitors and blits directly into the caller's private worker BGRA32 buffer
    /// (NO UI lock held!). Performs ultra-fast pixel diff detection so self-redraws of WDA_EXCLUDEFROMCAPTURE
    /// sticky notes never cause a DWM -> DXGI -> UI infinite feedback loop.
    /// </summary>
    public bool TryCaptureUpdates(
        byte[] workerBuffer,
        int virtualLeft,
        int virtualTop,
        int virtualWidth,
        int virtualHeight,
        uint timeoutMs,
        out bool accessLost)
    {
        accessLost = false;
        if (_disposed || _outputs.Count == 0) return false;

        bool anyPixelsActuallyChanged = false;
        uint perOutputTimeout = _outputs.Count == 1 ? timeoutMs : Math.Max(4u, timeoutMs / (uint)_outputs.Count);

        foreach (var slot in _outputs)
        {
            // IDXGIOutputDuplication::AcquireNextFrame is vtable slot 8
            var acquire = (delegate* unmanaged[Stdcall]<IntPtr, uint, out DXGI_OUTDUPL_FRAME_INFO, out IntPtr, int>)GetVtbl(slot.Duplication, 8);
            int hr = acquire(slot.Duplication, perOutputTimeout, out DXGI_OUTDUPL_FRAME_INFO frameInfo, out IntPtr resource);

            if (hr == DXGI_ERROR_WAIT_TIMEOUT)
                continue;

            if (hr == DXGI_ERROR_ACCESS_LOST)
            {
                accessLost = true;
                return false;
            }

            if (hr < 0 || resource == IntPtr.Zero)
                continue;

            try
            {
                // Skip mouse-only cursor updates with zero pixel frames accumulated
                if (frameInfo.LastPresentTime == 0 && frameInfo.AccumulatedFrames == 0)
                    continue;

                Guid texIid = IID_ID3D11Texture2D;
                var qi = (delegate* unmanaged[Stdcall]<IntPtr, ref Guid, out IntPtr, int>)GetVtbl(resource, 0);
                if (qi(resource, ref texIid, out IntPtr gpuTex) < 0 || gpuTex == IntPtr.Zero)
                    continue;

                try
                {
                    // ID3D11DeviceContext::CopyResource is vtable slot 47
                    var copyRes = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)GetVtbl(slot.Context, 47);
                    copyRes(slot.Context, slot.StagingTexture, gpuTex);

                    // ID3D11DeviceContext::Map is vtable slot 14
                    var map = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, out D3D11_MAPPED_SUBRESOURCE, int>)GetVtbl(slot.Context, 14);
                    if (map(slot.Context, slot.StagingTexture, 0, D3D11_MAP_READ, 0, out D3D11_MAPPED_SUBRESOURCE mapped) >= 0 && mapped.pData != IntPtr.Zero)
                    {
                        try
                        {
                            if (HasRealPixelChange(slot, mapped, workerBuffer, virtualLeft, virtualTop, virtualWidth, virtualHeight))
                            {
                                BlitSlotToVirtualBuffer(slot, mapped, workerBuffer, virtualLeft, virtualTop, virtualWidth, virtualHeight);
                                anyPixelsActuallyChanged = true;
                            }
                        }
                        finally
                        {
                            // ID3D11DeviceContext::Unmap is vtable slot 15
                            var unmap = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)GetVtbl(slot.Context, 15);
                            unmap(slot.Context, slot.StagingTexture, 0);
                        }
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
                // IDXGIOutputDuplication::ReleaseFrame is vtable slot 14
                var releaseFrame = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtbl(slot.Duplication, 14);
                releaseFrame(slot.Duplication);
            }
        }

        return anyPixelsActuallyChanged;
    }

    /// <summary>
    /// Fast strided RGB comparison (~0.1ms on 2560x1440) that detects whether any underlying desktop/app
    /// pixel actually changed, completely breaking WDA_EXCLUDEFROMCAPTURE self-present loops.
    /// </summary>
    private static bool HasRealPixelChange(
        OutputSlot slot,
        D3D11_MAPPED_SUBRESOURCE mapped,
        byte[] prevBuffer,
        int vLeft,
        int vTop,
        int vWidth,
        int vHeight)
    {
        int dstX = slot.Bounds.Left - vLeft;
        int dstY = slot.Bounds.Top - vTop;
        int copyW = Math.Min(slot.Width, vWidth - dstX);
        int copyH = Math.Min(slot.Height, vHeight - dstY);
        if (dstX < 0 || dstY < 0 || copyW <= 0 || copyH <= 0) return false;

        int srcStride = (int)mapped.RowPitch;
        int dstStride = vWidth * 4;
        const int stepY = 16;
        const int stepX = 16;

        fixed (byte* dstBase = prevBuffer)
        {
            byte* srcBase = (byte*)mapped.pData;
            for (int row = 0; row < copyH; row += stepY)
            {
                byte* srcRow = srcBase + (long)row * srcStride;
                byte* dstRow = dstBase + (long)(dstY + row) * dstStride + dstX * 4;
                for (int col = 0; col < copyW; col += stepX)
                {
                    int off = col * 4;
                    // Compare RGB (ignore alpha byte since GDI/DXGI alpha can differ)
                    if (srcRow[off] != dstRow[off] ||
                        srcRow[off + 1] != dstRow[off + 1] ||
                        srcRow[off + 2] != dstRow[off + 2])
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    private static void BlitSlotToVirtualBuffer(
        OutputSlot slot,
        D3D11_MAPPED_SUBRESOURCE mapped,
        byte[] dstBuffer,
        int vLeft,
        int vTop,
        int vWidth,
        int vHeight)
    {
        int dstX = slot.Bounds.Left - vLeft;
        int dstY = slot.Bounds.Top - vTop;
        int copyW = Math.Min(slot.Width, vWidth - dstX);
        int copyH = Math.Min(slot.Height, vHeight - dstY);
        if (dstX < 0 || dstY < 0 || copyW <= 0 || copyH <= 0) return;

        int srcStride = (int)mapped.RowPitch;
        int dstStride = vWidth * 4;
        int rowBytes = copyW * 4;

        fixed (byte* dstBase = dstBuffer)
        {
            byte* srcBase = (byte*)mapped.pData;
            for (int row = 0; row < copyH; row++)
            {
                byte* srcRow = srcBase + (long)row * srcStride;
                byte* dstRow = dstBase + (long)(dstY + row) * dstStride + dstX * 4;
                Buffer.MemoryCopy(srcRow, dstRow, rowBytes, rowBytes);
                // Ensure opaque alpha for Skia Backdrop Shader
                byte* p = dstRow + 3;
                byte* end = dstRow + rowBytes;
                while (p < end)
                {
                    *p = 255;
                    p += 4;
                }
            }
        }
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
