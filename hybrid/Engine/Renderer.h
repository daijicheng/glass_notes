#pragma once
#include "code_vertex.h"
#include "code_capture.h"
#include "code_blur.h"
#include "code_glass.h"
#include "code_toolbar.h"
#include "code_different.h"
#include "code_overlay.h"
#include "code_luminance.h"
#include "Chrome.h"
#include "DesktopJob.h"
#include "Images.h"

struct Plane {
    com_ptr<ID3D11Texture2D> texture;
    com_ptr<ID3D11ShaderResourceView> view;
    com_ptr<ID3D11RenderTargetView> target;
    void init(ID3D11Device* gpu,int w,int h,DXGI_FORMAT format) {
        *this={};
        D3D11_TEXTURE2D_DESC d{};
        d.Width=w; d.Height=h; d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
        d.Format=format; d.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET;
        check_hresult(gpu->CreateTexture2D(&d,nullptr,texture.put()));
        check_hresult(gpu->CreateShaderResourceView(texture.get(),nullptr,view.put()));
        check_hresult(gpu->CreateRenderTargetView(texture.get(),nullptr,target.put()));
    }
};
struct Recipe {
    float sigma, tint[4], optics[4], light[4];
};
struct Scene {
    float width,height,dpi,radius;
    float offset[2],source[2];
    float whiteScale,sigma,axis[2];
    float corner[4],tint[4],optics[4],light[4];
};
static_assert(sizeof(Scene)==112 && sizeof(Recipe)==52);
struct Renderer {
    Chrome ui;
    Pictures pictures;
    com_ptr<ID3D11PixelShader> luminance;
    Plane sample;
    com_ptr<ID3D11Texture2D> readback;
    bool reading{},adaptive=true;
    ULONGLONG lastSample{};
    float brightness=.8f;
    static constexpr auto bgra=DXGI_FORMAT_B8G8R8A8_UNORM;
    HWND hwnd{};
    com_ptr<ID3D11Device> gpu;
    com_ptr<ID3D11DeviceContext> ctx;
    com_ptr<IDCompositionDevice> comp;
    com_ptr<IDCompositionTarget> output;
    com_ptr<IDCompositionVisual> root;
    com_ptr<IDXGISwapChain1> swap;
    com_ptr<ID2D1Factory> factory;
    com_ptr<ID2D1RenderTarget> canvas;
    com_ptr<ID2D1SolidColorBrush> ink;
    com_ptr<ID3D11RenderTargetView> screen;
    com_ptr<ID3D11VertexShader> vertex;
    com_ptr<ID3D11PixelShader> capture, blur, glass, toolbar;
    com_ptr<ID3D11PixelShader> different;
    com_ptr<ID3D11PixelShader> overlay;
    Plane finished,layers[2];
    bool published{};
    static inline std::vector<Renderer*> windows;
    com_ptr<ID3D11Query> changed;
    int skipChecks{};
    bool pending{},queued{};
    winrt::handle complete{CreateEventW(nullptr,FALSE,FALSE,nullptr)};
    com_ptr<IDXGIDevice2> queue;
    com_ptr<ID3D11SamplerState> sampler;
    com_ptr<ID3D11Buffer> constants;
    Plane sharp, temp, soft, incoming;
    Scene scene{};
    struct Input {
        Region region{};
        Source stream;
        Plane raw;
        RECT sampled{};
        bool valid{},expanded{};
        ULONGLONG motionUntil{};
        void place(ID3D11Device* device,const Region& next,bool dragging){
            bool moved=!EqualRect(&region.bounds,&next.bounds);
            if(moved&&!dragging&&region.window)motionUntil=GetTickCount64()+180;
            bool changed=!EqualRect(&region.crop,&next.crop);
            // A static application may not send another frame on release.
            // Reuse a covering crop until its next real update.
            if(!dragging&&!moved&&valid&&expanded&&sampled.left<=next.crop.left&&
               sampled.top<=next.crop.top&&sampled.right>=next.crop.right&&sampled.bottom>=next.crop.bottom){
                region=next;expanded=false;return;
            }
            // A pure translation does not invalidate window-local pixels.
            // Keep the last crop only when it covers the new intersection.
            if(moved&&!dragging&&valid){
                RECT shifted=sampled;
                OffsetRect(&shifted,next.bounds.left-region.bounds.left,next.bounds.top-region.bounds.top);
                if(region.bounds.right-region.bounds.left==next.bounds.right-next.bounds.left&&
                   region.bounds.bottom-region.bounds.top==next.bounds.bottom-next.bounds.top&&
                   Renderer::covers(shifted,next.crop)){
                    sampled=shifted;region=next;stream.bounds=next.bounds;expanded=false;
                    return;
                }
            }
            if(moved||(!dragging&&(changed||expanded)))valid=false;
            region=next;
            stream.bounds=next.bounds;
            if(dragging)return;
            int w=next.crop.right-next.crop.left,h=next.crop.bottom-next.crop.top;
            D3D11_TEXTURE2D_DESC desc{};
            if(raw.texture)raw.texture->GetDesc(&desc);
            if(!raw.texture||expanded||int(desc.Width)<w||int(desc.Height)<h)
            {
                // Grow in bounded blocks on sliding edges. A vertical resize
                // must not increase the horizontal allocation on every event.
                if(moved&&raw.texture){
                    w=std::max(int(desc.Width),((w+127)/128)*128);
                    h=std::max(int(desc.Height),((h+127)/128)*128);
                }
                raw.init(device,w,h,stream.format());
            }
            expanded=false;
        }
    };
    std::map<HWND,ULONGLONG> cooldown;
    std::vector<Region> layout;
    std::vector<std::unique_ptr<Input>> sources;
    ULONGLONG retry{},opened{};
    bool layoutPosted{};
    ULONGLONG motionPresentUntil{},geometryChecked{};
    // Some shell windows coalesce location WinEvents even during a fast
    // sweep. Check only tracked sources, and rebuild the stack on mismatch.
    bool peerMoved(){
        auto now=GetTickCount64();
        if(now-geometryChecked<5)return false;
        geometryChecked=now;
        for(auto& input:sources){
            RECT current{};
            HWND target=input->region.window;
            if(!IsWindowVisible(target)||IsIconic(target)||
               FAILED(DwmGetWindowAttribute(target,DWMWA_EXTENDED_FRAME_BOUNDS,&current,sizeof(current)))||
               !EqualRect(&current,&input->region.bounds))return true;
        }
        return false;
    }
    bool live{},reblur=true;
    unsigned draws{},updates{},wgcFrames{},layerDraws{};
    int width{},height{};

    void init(HWND window) {
        hwnd=window;
        if(windows.empty()){
            check_hresult(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                nullptr,0,D3D11_SDK_VERSION,gpu.put(),nullptr,ctx.put()));
        }else{
            gpu=windows.front()->gpu;ctx=windows.front()->ctx;
        }
        auto device=gpu.as<IDXGIDevice>();
        queue=device.as<IDXGIDevice2>();
        com_ptr<IDXGIAdapter> adapter;
        check_hresult(device->GetAdapter(adapter.put()));
        com_ptr<IDXGIFactory2> dx;
        check_hresult(adapter->GetParent(__uuidof(IDXGIFactory2),dx.put_void()));
        DXGI_SWAP_CHAIN_DESC1 desc{};
        desc.Width=desc.Height=1;
        desc.Format=bgra; desc.SampleDesc.Count=1;
        desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT; desc.BufferCount=2;
        desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
        desc.AlphaMode=DXGI_ALPHA_MODE_PREMULTIPLIED;
        check_hresult(dx->CreateSwapChainForComposition(gpu.get(),&desc,nullptr,swap.put()));
        check_hresult(DCompositionCreateDevice(device.get(),__uuidof(IDCompositionDevice),comp.put_void()));
        check_hresult(comp->CreateTargetForHwnd(hwnd,TRUE,output.put()));
        check_hresult(comp->CreateVisual(root.put()));
        check_hresult(root->SetContent(swap.get()));
        check_hresult(output->SetRoot(root.get()));
        check_hresult(comp->Commit());
        check_hresult(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED,factory.put()));
        check_hresult(gpu->CreateVertexShader(code_vertex,sizeof(code_vertex),nullptr,vertex.put()));
        check_hresult(gpu->CreatePixelShader(code_capture,sizeof(code_capture),nullptr,capture.put()));
        check_hresult(gpu->CreatePixelShader(code_blur,sizeof(code_blur),nullptr,blur.put()));
        check_hresult(gpu->CreatePixelShader(code_glass,sizeof(code_glass),nullptr,glass.put()));
        check_hresult(gpu->CreatePixelShader(code_toolbar,sizeof(code_toolbar),nullptr,toolbar.put()));
        check_hresult(gpu->CreatePixelShader(code_different,sizeof(code_different),nullptr,different.put()));
        check_hresult(gpu->CreatePixelShader(code_overlay,sizeof(code_overlay),nullptr,overlay.put()));
        check_hresult(gpu->CreatePixelShader(code_luminance,sizeof(code_luminance),nullptr,luminance.put()));
        sample.init(gpu.get(),1,1,bgra);
        D3D11_TEXTURE2D_DESC descRead{};
        sample.texture->GetDesc(&descRead);
        descRead.Usage=D3D11_USAGE_STAGING;
        descRead.CPUAccessFlags=D3D11_CPU_ACCESS_READ;descRead.BindFlags=0;
        check_hresult(gpu->CreateTexture2D(&descRead,nullptr,readback.put()));
        ui.init();
        D3D11_QUERY_DESC query{D3D11_QUERY_OCCLUSION,0};
        check_hresult(gpu->CreateQuery(&query,changed.put()));
        D3D11_SAMPLER_DESC sd{};
        sd.Filter=D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        sd.AddressU=sd.AddressV=sd.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP;
        sd.ComparisonFunc=D3D11_COMPARISON_NEVER;
        check_hresult(gpu->CreateSamplerState(&sd,sampler.put()));
        D3D11_BUFFER_DESC bd{};
        bd.ByteWidth=sizeof(scene); bd.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        check_hresult(gpu->CreateBuffer(&bd,nullptr,constants.put()));
        windows.push_back(this);
    }
    ~Renderer(){
        std::erase(windows,this);
        for(auto r:windows)r->relayer();
    }
    void relayer(){
        reblur=true;
        if(windows.size()==1){finished={};layers[0]={};layers[1]={};published=false;}
        InvalidateRect(hwnd,nullptr,FALSE);
    }
    void material(Recipe const& r) {
        scene.sigma=r.sigma*scene.dpi/3.f;
        std::copy_n(r.tint,4,scene.tint);
        std::copy_n(r.optics,4,scene.optics);
        std::copy_n(r.light,4,scene.light);
        if(ui.collapsed){
            scene.sigma=std::min(18.f,r.sigma)*scene.dpi/3;
            scene.optics[0]=std::min(18.f,scene.optics[0]);
            scene.optics[1]=std::min(.045f,scene.optics[1]);
        }
        reblur=true;
    }
    void resize(int w,int h,float dpi) {
        pictures.reset();
        pending=false;
        barSource={};barHorizontal={};barSoft={};
        finished={};layers[0]={};layers[1]={};published=false;
        width=w; height=h;
        ctx->ClearState(); ink=nullptr;canvas=nullptr;screen=nullptr;
        check_hresult(swap->ResizeBuffers(2,w,h,bgra,0));
        com_ptr<IDXGISurface> buf;
        check_hresult(swap->GetBuffer(0,__uuidof(IDXGISurface),buf.put_void()));
        check_hresult(gpu->CreateRenderTargetView(buf.as<ID3D11Texture2D>().get(),nullptr,screen.put()));
        auto props=D2D1::RenderTargetProperties(D2D1_RENDER_TARGET_TYPE_DEFAULT,
            D2D1::PixelFormat(bgra,D2D1_ALPHA_MODE_PREMULTIPLIED),96,96);
        check_hresult(factory->CreateDxgiSurfaceRenderTarget(buf.get(),&props,canvas.put()));
        check_hresult(canvas->CreateSolidColorBrush(D2D1::ColorF(0x142034),ink.put()));
        canvas->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
        sharp.init(gpu.get(),w,h,bgra);
        incoming.init(gpu.get(),w,h,bgra);
        temp.init(gpu.get(),w,h,bgra);
        soft.init(gpu.get(),w,h,bgra);
        float base[]={.87f,.9f,.93f,1};
        ctx->ClearRenderTargetView(sharp.target.get(),base);
        layout.clear();live=false;queued=false;
        for(auto& input:sources){
            input->valid=input->expanded=false;
            input->raw={};
        }
        scene.source[0]=scene.width=float(w);scene.source[1]=scene.height=float(h);
        ui.size(w,h,dpi);
        scene.dpi=dpi;scene.radius=std::min(28.f,ui.height*.5f);
        double angle=(ui.height<=46.5f?0:3.14159265358979/4), s=sin(angle), d=1-cos(angle);
        double c=s?d/tan(angle):0, b=s?1.5*d*d/(s*s*s):0;
        scene.corner[0]=float(b);scene.corner[1]=float(c);
        scene.corner[2]=float(d);scene.corner[3]=float(3*b+c-s);
        reblur=true;
    }
    void pass(ID3D11PixelShader* shader,ID3D11RenderTargetView* out,Plane& src,Plane* second=nullptr) {
        D3D11_VIEWPORT vp{0,0,scene.width,scene.height,0,1};
        if(shader==toolbar.get()){vp.TopLeftX=scene.offset[0];vp.TopLeftY=scene.offset[1];}
        if(shader==luminance.get())vp.Width=vp.Height=1;
        ctx->RSSetViewports(1,&vp);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vertex.get(),nullptr,0);
        ctx->PSSetShader(shader,nullptr,0);
        ctx->UpdateSubresource(constants.get(),0,nullptr,&scene,0,0);
        auto cb=constants.get();auto sm=sampler.get();
        ctx->PSSetConstantBuffers(0,1,&cb);ctx->PSSetSamplers(0,1,&sm);
        ctx->OMSetRenderTargets(1,&out,nullptr);
        ID3D11ShaderResourceView* views[]={src.view.get(),second?second->view.get():nullptr};
        ctx->PSSetShaderResources(0,2,views);
        ctx->Draw(3,0);
        views[0]=views[1]=nullptr;
        ctx->PSSetShaderResources(0,2,views);
        ctx->OMSetRenderTargets(0,nullptr,nullptr);
    }
    void accept() {
        std::swap(sharp,incoming);
        ++updates;
        live=reblur=true;
        InvalidateRect(hwnd,nullptr,FALSE);
    }
    void resolve(){
        if(!pending)return;
        pending=false;
        if(std::exchange(queued,false))PostMessage(hwnd,FrameReady,0,0);
        UINT64 pixels{};
        if(ctx->GetData(changed.get(),&pixels,sizeof(pixels),D3D11_ASYNC_GETDATA_DONOTFLUSH)==S_OK){
            if(!pixels)return;
            skipChecks=3;
        }
        accept();
    }
    void compare() {
        // Continuous motion bypasses comparisons. When the stream settles,
        // only query the number of changed pixels after the GPU signals.
        if(!live||skipChecks>0||!complete){
            if(skipChecks>0)--skipChecks;
            accept();return;
        }
        ctx->Begin(changed.get());
        pass(different.get(),temp.target.get(),incoming,&sharp);
        ctx->End(changed.get());
        pending=SUCCEEDED(queue->EnqueueSetEvent(complete.get()));
        if(!pending)accept();
    }
    void resetSources(){
        sources.clear();live=false;retry=0;queued=false;
    }
    unsigned sessionStarts{},captureErrors{};
    ULONGLONG dragLayoutDue{},whiteDue{};
    HMONITOR colorMonitor{};
    void failed(HWND window,ULONGLONG now){
        ++captureErrors;
        cooldown[window]=now+3000;
        if(!retry||retry>now+3000)retry=now+3000;
    }
    // A DXGI screen snapshot may contain the old note, unrelated foreground
    // windows or black pixels. For exposed shell pixels, crop a clean layer
    // in physical screen coordinates before compositing live application frames.
    Plane desktop;
    RECT desktopArea{},desktopBounds{};
    HWND desktopWindow{};
    ULONGLONG desktopDue{},desktopKeepUntil{};
    std::shared_ptr<DesktopJob> desktopJob;
    bool hasDesktop()const{return !layout.empty()&&layout.back().desktop;}
    static bool covers(RECT tile,RECT pos){
        return tile.left<=pos.left&&tile.right>=pos.right&&tile.top<=pos.top&&tile.bottom>=pos.bottom;
    }
    void requestDesktop(RECT pos,bool dragging){
        // Give the worker time to recenter before the pointer reaches a tile edge.
        InflateRect(&pos,dragging?768:96,dragging?512:96);
        RECT tile{};
        if(!IntersectRect(&tile,&pos,&desktopBounds))return;
        desktopJob=DesktopJob::start(desktopWindow,desktopBounds,tile);
    }
    void prepareDrag(RECT start){
        if(hasDesktop()&&desktopWindow==layout.back().window&&!desktopJob)
            requestDesktop(start,true);
    }
    bool updateDesktop(RECT area,ULONGLONG now,bool dragging){
        if(!hasDesktop()){
            if(!dragging&&now>=desktopKeepUntil){desktop={};desktopWindow=nullptr;}
            if(desktopJob&&desktopJob->done)desktopJob.reset();
            return false;
        }
        // A window can cover and uncover the note repeatedly in one sweep.
        // Retain the clean shell crop briefly to avoid holes on the return trip.
        desktopKeepUntil=now+1200;
        auto& layer=layout.back();
        if(desktopWindow!=layer.window||!EqualRect(&desktopBounds,&layer.bounds)){
            desktop={};desktopBounds=layer.bounds;desktopWindow=layer.window;desktopDue=0;
        }
        bool fresh=false;
        if(desktopJob&&desktopJob->done){
            auto job=std::move(desktopJob);
            if(job->shell==desktopWindow&&EqualRect(&job->bounds,&desktopBounds)){
                if(job->ok){
                    if(covers(job->area,layer.crop)){
                        int w=job->area.right-job->area.left,h=job->area.bottom-job->area.top;
                        if(!desktop.texture||w!=desktopArea.right-desktopArea.left||h!=desktopArea.bottom-desktopArea.top)
                            desktop.init(gpu.get(),w,h,bgra);
                        desktopArea=job->area;
                        ctx->UpdateSubresource(desktop.texture.get(),0,nullptr,job->pixels.data(),w*4,0);
                        fresh=true;
                        desktopDue=now+5000;
                    }
                }else{++captureErrors;desktopDue=now+1000;}
            }
        }
        RECT nearEdge=area,needed{};
        if(dragging)InflateRect(&nearEdge,192,128);
        IntersectRect(&needed,&nearEdge,&desktopBounds);
        if(!dragging&&desktop.texture&&(desktopArea.right-desktopArea.left>width+192||
           desktopArea.bottom-desktopArea.top>height+192))desktopDue=0;
        if(!desktopJob&&(now>=desktopDue||(desktop.texture&&!covers(desktopArea,needed))))
            requestDesktop(area,dragging);
        return fresh;
    }
    bool copyDesktop(Plane& destination,RECT area){
        RECT visible{};
        if(!desktop.texture||!IntersectRect(&visible,&area,&desktopBounds)||!covers(desktopArea,visible))return false;
        D3D11_BOX box{UINT(visible.left-desktopArea.left),UINT(visible.top-desktopArea.top),0,
                      UINT(visible.right-desktopArea.left),UINT(visible.bottom-desktopArea.top),1};
        ctx->CopySubresourceRegion(destination.texture.get(),0,visible.left-area.left,visible.top-area.top,0,
            desktop.texture.get(),0,&box);
        return true;
    }
    void clearObsolete(){
        if(live)return;
        const float neutral[]={.87f,.9f,.93f,1};
        ctx->ClearRenderTargetView(sharp.target.get(),neutral);
        live=reblur=true;
        InvalidateRect(hwnd,nullptr,FALSE);
    }
    void refresh(bool checkLayout,const RECT* dragPos=nullptr) {
        // Multiple frame pools may signal while the comparison is still
        // queued. Leave their frames in the pools until the event fires.
        if(pending&&!checkLayout){queued=true;return;}
        resolve();
        RECT r{};
        if(dragPos)r=*dragPos;else GetWindowRect(hwnd,&r);
        if(r.right-r.left!=width||r.bottom-r.top!=height||IsIconic(hwnd))return;
        auto now=GetTickCount64();
        if(dragPos&&now>=dragLayoutDue){checkLayout=true;dragLayoutDue=now+48;}
        if(checkLayout){
            auto monitor=MonitorFromRect(&r,MONITOR_DEFAULTTONEAREST);
            if(monitor!=colorMonitor||now>=whiteDue){
                float scale=captureScale(monitor);
                if((scale==0)!=(scene.whiteScale==0)){
                    resetSources();layout.clear();cooldown.clear();
                }else if(scale!=scene.whiteScale)live=false;
                scene.whiteScale=scale;colorMonitor=monitor;whiteDue=now+5000;
            }
            auto regions=behind(hwnd,r);
            if(regions!=layout||(!sources.empty()&&regions.empty())||(retry!=0&&now>=retry)){
                std::vector<std::unique_ptr<Input>> next;
                retry=0;
                std::erase_if(cooldown,[now](const auto& pair){return pair.second<=now;});
                for(auto& region:regions){
                    if(region.desktop)continue;
                    auto blocked=cooldown.find(region.window);
                    if(blocked!=cooldown.end()){
                        if(!retry||retry>blocked->second)retry=blocked->second;
                        continue;
                    }
                    auto old=std::find_if(sources.begin(),sources.end(),[&](auto const& item){
                        return item&&item->region.window==region.window;
                    });
                    if(old!=sources.end()){
                        (*old)->place(gpu.get(),region,dragPos!=nullptr);
                        next.push_back(std::move(*old));continue;
                    }
                    try{
                        auto input=std::make_unique<Input>();
                        input->stream.open(hwnd,region.window,region.bounds,gpu.get(),scene.whiteScale==0);
                        ++sessionStarts;
                        input->place(gpu.get(),region,dragPos!=nullptr);
                        next.push_back(std::move(input));
                    }catch(winrt::hresult_error const&){failed(region.window,now);}
                }
                layout=std::move(regions);
                sources=std::move(next);
                opened=now;live=false;
            }
        }
        bool fresh=(dragPos||checkLayout)&&updateDesktop(r,now,dragPos!=nullptr);
        bool waiting=false;
        for(auto& s:sources){
            try {
                RECT crop=s->region.crop;
                if(dragPos){
                    // A moving crop lets consecutive pointer events share one
                    // WGC frame. Close each frame as soon as the GPU copy is queued.
                    if(!s->stream.signal->pending&&s->valid)continue;
                    RECT area=r;
                    InflateRect(&area,64,64);
                    if(!IntersectRect(&crop,&area,&s->region.bounds))continue;
                    if(!s->expanded){
                        s->raw.init(gpu.get(),width+128,height+128,s->stream.format());
                        s->valid=false;s->expanded=true;
                    }
                }
                Plane larger;
                if(!dragPos&&now<s->motionUntil){
                    motionPresentUntil=s->motionUntil;
                    // Keep a capture margin on both sides. On reversal the
                    // next layout can translate it before another WGC frame arrives.
                    if(!s->stream.signal->pending&&s->valid)continue;
                    RECT padded=r;
                    InflateRect(&padded,128,96);
                    IntersectRect(&crop,&padded,&s->region.bounds);
                    D3D11_TEXTURE2D_DESC d{};
                    s->raw.texture->GetDesc(&d);
                    if(int(d.Width)<crop.right-crop.left||int(d.Height)<crop.bottom-crop.top)
                        larger.init(gpu.get(),width+256,height+192,s->stream.format());
                }
                auto& target=larger.texture?larger:s->raw;
                if(s->stream.copy(ctx.get(),target.texture.get(),crop)){
                    if(larger.texture)s->raw=std::move(larger);
                    s->sampled=crop;
                    s->valid=fresh=true;++wgcFrames;
                }
            }catch(winrt::hresult_error const&){
                failed(s->region.window,now);s.reset();live=false;continue;
            }
            waiting|=!s->valid;
        }
        std::erase_if(sources,[](const auto& input){return !input;});
        // Keep the last composited frame while the correct desktop tile is in flight.
        if(!dragPos&&((!fresh&&live)||(waiting&&now-opened<100)))return;
        // During drag the snapshot fills only strips not yet covered by live crops.
        Plane* previous=dragPos?&sharp:nullptr;
        if(hasDesktop()){
            Plane& base=dragPos?sharp:incoming;
            if(copyDesktop(base,r)){
                previous=&base;
                if(dragPos)reblur=true;
            }else if(!dragPos&&desktopJob)return;
        }
        auto prior=scene;
        for(auto i=sources.rbegin();i!=sources.rend();++i){
            auto& input=**i;
            if(!input.valid)continue;
            auto crop=input.sampled;
            scene.offset[0]=float(r.left-crop.left);scene.offset[1]=float(r.top-crop.top);
            scene.source[0]=float(crop.right-crop.left);scene.source[1]=float(crop.bottom-crop.top);
            scene.axis[0]=previous?1.f:0.f;
            Plane* next=previous==&incoming?&temp:&incoming;
            pass(capture.get(),next->target.get(),input.raw,previous);
            previous=next;
        }
        scene=prior;
        if(!previous){clearObsolete();return;}
        if(previous==&sharp)return;
        if(previous==&temp)std::swap(temp,incoming);
        if(dragPos){std::swap(sharp,incoming);reblur=true;++updates;}
        else compare();
    }
    Plane& background(RECT pos){
        if(windows.size()==1)return sharp;
        std::vector<Renderer*> below;
        for(HWND other=GetWindow(hwnd,GW_HWNDNEXT);other;other=GetWindow(other,GW_HWNDNEXT)){
            RECT area{},hit{};
            if(!IsWindowVisible(other)||IsIconic(other)||!GetWindowRect(other,&area)||!IntersectRect(&hit,&pos,&area))continue;
            auto it=std::find_if(windows.begin(),windows.end(),[&](auto item){return item->hwnd==other;});
            if(it==windows.end()){
                if(!(GetWindowLongPtr(other,GWL_EXSTYLE)&WS_EX_TRANSPARENT))break;
                continue;
            }
            if((*it)->published)below.push_back(*it);
        }
        Plane* result=&sharp;
        int i=0;
        auto prior=scene;
        for(auto it=below.rbegin();it!=below.rend();++it){
            auto lower=*it;
            RECT area{};GetWindowRect(lower->hwnd,&area);
            scene.offset[0]=float(pos.left-area.left);scene.offset[1]=float(pos.top-area.top);
            scene.source[0]=float(lower->width);scene.source[1]=float(lower->height);
            auto& dest=layers[i++%2];
            if(!dest.texture)dest.init(gpu.get(),width,height,bgra);
            pass(overlay.get(),dest.target.get(),*result,&lower->finished);
            ++layerDraws;
            result=&dest;
        }
        scene=prior;
        return *result;
    }
    void publish(RECT pos){
        if(windows.size()==1)return;
        bool copied=false;
        for(HWND upper=GetWindow(hwnd,GW_HWNDPREV);upper;upper=GetWindow(upper,GW_HWNDPREV)){
            auto it=std::find_if(windows.begin(),windows.end(),[&](auto item){return item->hwnd==upper;});
            RECT hit{},area{};
            if(it==windows.end()||!GetWindowRect(upper,&area)||!IntersectRect(&hit,&pos,&area))continue;
            if(!copied){
                if(!finished.texture)finished.init(gpu.get(),width,height,bgra);
                com_ptr<ID3D11Texture2D> src;
                check_hresult(swap->GetBuffer(0,__uuidof(ID3D11Texture2D),src.put_void()));
                ctx->CopyResource(finished.texture.get(),src.get());
                copied=published=true;
            }
            (*it)->relayer();
        }
        if(!copied){published=false;finished={};}
    }
    void contrast(Editor& editor){
        if(reading){
            D3D11_MAPPED_SUBRESOURCE data{};
            if(SUCCEEDED(ctx->Map(readback.get(),0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&data))){
                brightness=static_cast<unsigned char*>(data.pData)[2]/255.f;
                ctx->Unmap(readback.get(),0);reading=false;
            }
        }
        bool light=ui.style==1||ui.style==4||((ui.style==0||ui.style==5)&&
            (!adaptive||brightness<(ui.style==5?.56f:.72f)));
        COLORREF fg=light?RGB(248,250,252):RGB(15,23,42);
        if(ui.light!=light||editor.font.crTextColor!=fg){
            ui.light=light;editor.font.crTextColor=fg;
            editor.send(WM_SYSCOLORCHANGE);
            editor.invalidate();
        }
    }
    // Refract the already painted note (including editor content), then
    // draw the controls sharply on top. Only the capsule-sized strip is copied.
    Plane barSource,barHorizontal,barSoft;
    void toolbarGlass(){
        int w=int(std::round((Chrome::barWidth+16)*scene.dpi));
        int h=int(std::round((Chrome::barHeight+16)*scene.dpi));
        int x=(width-w)/2,y=height-int(std::round((8+Chrome::barBottom)*scene.dpi))-h/2;
        if(x<0||y<0||x+w>width||y+h>height)return;
        if(!barSource.texture){
            barSource.init(gpu.get(),w,h,bgra);
            barHorizontal.init(gpu.get(),w,h,bgra);
            barSoft.init(gpu.get(),w,h,bgra);
        }
        com_ptr<ID3D11Texture2D> surface;
        check_hresult(swap->GetBuffer(0,__uuidof(ID3D11Texture2D),surface.put_void()));
        D3D11_BOX box{UINT(x),UINT(y),0,UINT(x+w),UINT(y+h),1};
        ctx->CopySubresourceRegion(barSource.texture.get(),0,0,0,0,surface.get(),0,&box);
        auto saved=scene;
        scene={};
        scene.width=float(w);scene.height=float(h);scene.dpi=saved.dpi;
        scene.radius=Chrome::barHeight*.5f;
        Recipe recipe{5.4f,{1,1,1,.34f},{10,.019f,1.50f,9},{.96f,.36f,.45f,1}};
        if(ui.light){
            recipe.tint[0]=.075f;recipe.tint[1]=.12f;recipe.tint[2]=.19f;recipe.tint[3]=.43f;
        }
        material(recipe);
        scene.axis[0]=1;pass(blur.get(),barHorizontal.target.get(),barSource);
        scene.axis[0]=0;scene.axis[1]=1;pass(blur.get(),barSoft.target.get(),barHorizontal);
        scene.offset[0]=float(x);scene.offset[1]=float(y);
        scene.whiteScale=ui.fade;
        pass(toolbar.get(),screen.get(),barSource,&barSoft);
        scene=saved;reblur=false;
    }
    void paint(Editor& editor,bool pinned,bool present=true,const RECT* dest=nullptr) {
        RECT pos{};GetWindowRect(hwnd,&pos);
        if(dest)pos=*dest;
        Plane& image=background(pos);
        if(!reading&&(ui.style==0||ui.style==5)&&GetTickCount64()-lastSample>160){
            pass(luminance.get(),sample.target.get(),image);
            ctx->CopyResource(readback.get(),sample.texture.get());
            lastSample=GetTickCount64();reading=true;
        }
        if(reblur){
            scene.axis[0]=1;scene.axis[1]=0;pass(blur.get(),temp.target.get(),image);
            scene.axis[0]=0;scene.axis[1]=1;pass(blur.get(),soft.target.get(),temp);
            reblur=false;
        }
        pass(glass.get(),screen.get(),image,&soft);
        canvas->BeginDraw();
        ink->SetColor(D2D1::ColorF(ui.light?0xf8fafc:0x0f172a));
        if(!ui.collapsed&&!ui.manage){
            pictures.underlay(editor,canvas.get(),scene.dpi,ink.get(),ui.light);
            editor.draw(canvas.get(),ink.get());
            pictures.draw(editor,canvas.get(),scene.dpi,ink.get());
            if(ui.fade>0){
                check_hresult(canvas->EndDraw());
                toolbarGlass();
                canvas->BeginDraw();
            }
        }
        ui.draw(canvas.get(),ink.get(),pinned);
        check_hresult(canvas->EndDraw());
        if(present)publish(pos);
        // Flip-sequential composition still synchronizes to DWM. During
        // peer motion let DXGI replace queued frames with the newest layout.
        if(present)check_hresult(swap->Present(GetTickCount64()<motionPresentUntil?0:1,0));
        ++draws;
    }
};
