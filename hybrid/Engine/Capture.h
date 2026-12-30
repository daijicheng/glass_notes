#pragma once
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <dwmapi.h>
#include <memory>
#include <atomic>
#include <vector>

namespace cap = winrt::Windows::Graphics::Capture;
namespace dx = winrt::Windows::Graphics::DirectX;
using winrt::check_hresult;
using winrt::com_ptr;

constexpr UINT FrameReady = WM_APP+9;
// Zero selects native SDR BGRA. Positive values select linear FP16 and
// describe the inverse SDR reference white on an advanced-color output.
inline float captureScale(HMONITOR monitor) {
    MONITORINFOEX info{};
    info.cbSize=sizeof(info);
    if(!GetMonitorInfo(monitor,&info))return 1;
    UINT32 n=0,m=0;
    if(GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS,&n,&m))return 1;
    std::vector<DISPLAYCONFIG_PATH_INFO> paths(n);
    std::vector<DISPLAYCONFIG_MODE_INFO> modes(m);
    if(QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS,&n,paths.data(),&m,modes.data(),nullptr))return 1;
    for(UINT32 i=0;i<n;i++) {
        auto& p=paths[i];
        DISPLAYCONFIG_SOURCE_DEVICE_NAME name{};
        name.header={DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,sizeof(name),p.sourceInfo.adapterId,p.sourceInfo.id};
        if(DisplayConfigGetDeviceInfo(&name.header)||_wcsicmp(info.szDevice,name.viewGdiDeviceName))continue;
        DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO color{};
        color.header={DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO,sizeof(color),p.targetInfo.adapterId,p.targetInfo.id};
        if(!DisplayConfigGetDeviceInfo(&color.header)&&!color.advancedColorEnabled)return 0;
        DISPLAYCONFIG_SDR_WHITE_LEVEL white{};
        white.header={DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL,sizeof(white),p.targetInfo.adapterId,p.targetInfo.id};
        if(!DisplayConfigGetDeviceInfo(&white.header)&&white.SDRWhiteLevel>=1000&&white.SDRWhiteLevel<=10000)
            return 1000.f/white.SDRWhiteLevel;
    }
    return 1;
}
struct Signal {
    std::atomic<bool> pending{false};
    HWND hwnd{};
};

// One outstanding notification per frame pool. No COM frame or host pointer
// crosses the worker/UI boundary.
struct Source {
    cap::Direct3D11CaptureFramePool pool{nullptr};
    cap::GraphicsCaptureSession session{nullptr};
    dx::Direct3D11::IDirect3DDevice shared{nullptr};
    winrt::event_token token{};
    std::shared_ptr<Signal> signal=std::make_shared<Signal>();
    HWND target{};
    RECT bounds{};
    winrt::Windows::Graphics::SizeInt32 size{};
    bool sdr{};
    DXGI_FORMAT format()const{return sdr?DXGI_FORMAT_B8G8R8A8_UNORM:DXGI_FORMAT_R16G16B16A16_FLOAT;}
    dx::DirectXPixelFormat poolFormat()const{
        return sdr?dx::DirectXPixelFormat::B8G8R8A8UIntNormalized:dx::DirectXPixelFormat::R16G16B16A16Float;
    }
    void open(HWND owner, HWND window, RECT r, ID3D11Device* gpu,bool useSdr) {
        sdr=useSdr;
        auto factory=winrt::get_activation_factory<cap::GraphicsCaptureItem,IGraphicsCaptureItemInterop>();
        cap::GraphicsCaptureItem item{nullptr};
        check_hresult(factory->CreateForWindow(window,winrt::guid_of<cap::GraphicsCaptureItem>(),winrt::put_abi(item)));
        auto device=com_ptr<ID3D11Device>{};
        device.copy_from(gpu);
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(),
            reinterpret_cast<IInspectable**>(winrt::put_abi(shared))));
        bounds=r;
        size=item.Size();
        pool=cap::Direct3D11CaptureFramePool::CreateFreeThreaded(shared,poolFormat(),2,size);
        session=pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled(false);
        try { session.IsBorderRequired(false); } catch(winrt::hresult_error const&) {}
        signal->hwnd=owner;
        token=pool.FrameArrived([s=signal](auto const&,auto const&){
            if(!s->pending.exchange(true)) PostMessageW(s->hwnd,FrameReady,0,0);
        });
        target=window;
        session.StartCapture();
    }
    bool copy(ID3D11DeviceContext* ctx, ID3D11Texture2D* local, RECT& note) {
        signal->pending=false;
        auto frame=pool.TryGetNextFrame();
        if(!frame) return false;
        struct Close { cap::Direct3D11CaptureFrame& frame; ~Close(){try{if(frame)frame.Close();}catch(...){}} } close{frame};
        auto actual=frame.ContentSize();
        // Item.Size can include the invisible resize border. ContentSize is
        // the visible frame, not a contract that it equals the pool capacity.
        if(actual.Width<=0||actual.Height<=0)return false;
        if(actual.Width>size.Width||actual.Height>size.Height){
            // Recreate only the pool, with no checked-out frame or surface.
            frame.Close();frame=nullptr;
            pool.Recreate(shared,poolFormat(),2,actual);
            size=actual;
            return false;
        }
        auto access=frame.Surface().as<Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> texture;
        check_hresult(access->GetInterface(__uuidof(ID3D11Texture2D),texture.put_void()));
        D3D11_TEXTURE2D_DESC desc{};texture->GetDesc(&desc);
        note.right=std::min(note.right,bounds.left+std::min<LONG>(actual.Width,desc.Width));
        note.bottom=std::min(note.bottom,bounds.top+std::min<LONG>(actual.Height,desc.Height));
        long x=note.left-bounds.left, y=note.top-bounds.top;
        long w=note.right-note.left, h=note.bottom-note.top;
        if(x<0||y<0||w<=0||h<=0)return false;
        D3D11_BOX box{UINT(x),UINT(y),0,UINT(x+w),UINT(y+h),1};
        ctx->CopySubresourceRegion(local,0,0,0,0,texture.get(),0,&box);
        return true;
    }
    ~Source() {
        try { if(pool) pool.FrameArrived(token); } catch(...) {}
        try { if(session) session.Close(); } catch(...) {}
        try { if(pool) pool.Close(); } catch(...) {}
    }
};

struct Region {
    HWND window;
    RECT bounds, crop;
    bool desktop{};
    bool operator==(const Region& b)const {
        return desktop==b.desktop && window==b.window && EqualRect(&bounds,&b.bounds) && EqualRect(&crop,&b.crop);
    }
};

// Collect top to bottom, stopping at a full opaque interior. Never include
// the composited screen (and hence our own previous visual) as a live input.
inline std::vector<Region> behind(HWND note,RECT r) {
    std::vector<Region> stack;
    for(HWND p=GetWindow(note,GW_HWNDNEXT);p&&stack.size()<6;p=GetWindow(p,GW_HWNDNEXT)){
        if(!IsWindowVisible(p)||IsIconic(p))continue;
        DWORD pid{},cloaked{};
        GetWindowThreadProcessId(p,&pid);
        if(pid==GetCurrentProcessId())continue;
        DwmGetWindowAttribute(p,DWMWA_CLOAKED,&cloaked,sizeof(cloaked));
        RECT b{},hit{};
        if(cloaked||FAILED(DwmGetWindowAttribute(p,DWMWA_EXTENDED_FRAME_BOUNDS,&b,sizeof(b)))||
            !IntersectRect(&hit,&r,&b))continue;
        wchar_t name[64]{};
        GetClassName(p,name,64);
        // Transient system popups can be destroyed between enumeration and
        // acquisition, and must never become permanent glass layers.
        if(!_wcsicmp(name,L"tooltips_class32")||!wcscmp(name,L"#32768")||
            !wcscmp(name,L"SysShadow")||!wcscmp(name,L"CToolTipEx")||!wcscmp(name,L"DuiShadowWnd"))continue;
        bool shell=!wcscmp(name,L"WorkerW")||!wcscmp(name,L"Progman");
        LONG_PTR ex=GetWindowLongPtr(p,GWL_EXSTYLE);
        if((ex&WS_EX_TRANSPARENT)&&!shell)continue;
        stack.push_back({p,b,hit,shell});
        if(shell||(!(ex&WS_EX_LAYERED)&&b.left+12<=r.left&&b.top+12<=r.top&&
            b.right-12>=r.right&&b.bottom-12>=r.bottom))break;
    }
    return stack;
}
