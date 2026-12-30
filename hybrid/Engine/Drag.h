#pragma once
// Drag-only GPU resources. The regular window stays at its original position
// until handoff. Commit the new surface and its desktop offset together.
struct Drag {
    Renderer& r;
    HWND proxy{};
    RECT start{}, monitor{}, last{};
    POINT cursor{};
    Plane original, desktop;
    float encoding=-1;
    com_ptr<IDCompositionTarget> output;
    com_ptr<IDCompositionVisual> visual;
    com_ptr<IDCompositionSurface> surface;
    bool shown=false;
    unsigned frames{};
    ULONGLONG lastMove{};
    Drag(Renderer& renderer):r(renderer){}
    void snapshot(){
        com_ptr<IDXGIAdapter> adapter;
        check_hresult(r.gpu.as<IDXGIDevice>()->GetAdapter(adapter.put()));
        HMONITOR m=MonitorFromWindow(r.hwnd,MONITOR_DEFAULTTONEAREST);
        for(UINT i=0;;i++){
            com_ptr<IDXGIOutput> out;
            if(FAILED(adapter->EnumOutputs(i,out.put())))return;
            DXGI_OUTPUT_DESC info{};
            if(FAILED(out->GetDesc(&info))||info.Monitor!=m||info.Rotation!=DXGI_MODE_ROTATION_IDENTITY)continue;
            monitor=info.DesktopCoordinates;
            auto dx=out.as<IDXGIOutput5>();
            DXGI_FORMAT formats[]={DXGI_FORMAT_R16G16B16A16_FLOAT,Renderer::bgra};
            com_ptr<IDXGIOutputDuplication> duplication;
            float scale=captureScale(m);
            check_hresult(dx->DuplicateOutput1(r.gpu.get(),0,scale==0?1:2,formats+(scale==0?1:0),duplication.put()));
            DXGI_OUTDUPL_FRAME_INFO frame{};
            com_ptr<IDXGIResource> resource;
            if(FAILED(duplication->AcquireNextFrame(35,&frame,resource.put())))return;
            auto tex=resource.as<ID3D11Texture2D>();
            D3D11_TEXTURE2D_DESC desc{};
            tex->GetDesc(&desc);
            desktop.init(r.gpu.get(),desc.Width,desc.Height,desc.Format);
            r.ctx->CopyResource(desktop.texture.get(),tex.get());
            check_hresult(duplication->ReleaseFrame());
            if(desc.Format==DXGI_FORMAT_R16G16B16A16_FLOAT)encoding-=scale;
            return;
        }
    }
    void begin(){
        r.dragLayoutDue=0;
        GetWindowRect(r.hwnd,&start);last=start;
        GetCursorPos(&cursor);
        r.prepareDrag(start);
        try{snapshot();}catch(winrt::hresult_error const&){desktop={};}
        original.init(r.gpu.get(),r.width,r.height,Renderer::bgra);
        r.ctx->CopyResource(original.texture.get(),r.sharp.texture.get());
        proxy=CreateWindowEx(WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE|WS_EX_NOREDIRECTIONBITMAP|WS_EX_TRANSPARENT,
            L"STATIC",L"",WS_POPUP,GetSystemMetrics(SM_XVIRTUALSCREEN),GetSystemMetrics(SM_YVIRTUALSCREEN),
            GetSystemMetrics(SM_CXVIRTUALSCREEN),GetSystemMetrics(SM_CYVIRTUALSCREEN),r.hwnd,nullptr,nullptr,nullptr);
        if(!proxy)winrt::throw_last_error();
        check_hresult(r.comp->CreateTargetForHwnd(proxy,TRUE,output.put()));
        check_hresult(r.comp->CreateVisual(visual.put()));
        check_hresult(r.comp->CreateSurface(r.width,r.height,Renderer::bgra,DXGI_ALPHA_MODE_PREMULTIPLIED,surface.put()));
        check_hresult(visual->SetContent(surface.get()));
        check_hresult(output->SetRoot(visual.get()));
        ShowWindow(proxy,SW_SHOWNOACTIVATE);
    }
    void frame(int dx,int dy,Editor& editor,bool pinned,bool backgroundOnly=false){
        RECT pos=start;OffsetRect(&pos,dx,dy);
        MONITORINFO info{sizeof(info)};
        if(GetMonitorInfo(MonitorFromRect(&pos,MONITOR_DEFAULTTONEAREST),&info)){
            auto w=info.rcWork;
            int pad=MulDiv(8,GetDpiForWindow(r.hwnd),96);
            if(abs(pos.left+pad-w.left)<=14)dx=w.left+8-pad-start.left;
            else if(abs(pos.right-pad-w.right)<=14)dx=w.right-8+pad-start.right;
            if(abs(pos.top+pad-w.top)<=14)dy=w.top+8-pad-start.top;
            else if(abs(pos.bottom-pad-w.bottom)<=14)dy=w.bottom-8+pad-start.bottom;
            pos=start;OffsetRect(&pos,dx,dy);
        }
        if(!backgroundOnly&&EqualRect(&pos,&last))return;
        if(!backgroundOnly)lastMove=GetTickCount64();
        last=pos;
        if(!r.hasDesktop()&&desktop.texture&&pos.left>=monitor.left&&pos.top>=monitor.top&&pos.right<=monitor.right&&pos.bottom<=monitor.bottom){
            auto prior=r.scene;
            r.scene.source[0]=float(monitor.right-monitor.left);
            r.scene.source[1]=float(monitor.bottom-monitor.top);
            r.scene.offset[0]=float(pos.left-monitor.left);r.scene.offset[1]=float(pos.top-monitor.top);
            r.scene.axis[0]=float(dx);r.scene.axis[1]=float(dy);
            r.scene.whiteScale=encoding;
            r.pass(r.capture.get(),r.sharp.target.get(),desktop,&original);
            r.scene=prior;r.reblur=true;
        }
        r.refresh(false,&pos);
        r.contrast(editor);
        r.paint(editor,pinned,false,&pos);
        com_ptr<ID3D11Texture2D> src,dst;
        check_hresult(r.swap->GetBuffer(0,__uuidof(ID3D11Texture2D),src.put_void()));
        POINT origin{};
        check_hresult(surface->BeginDraw(nullptr,__uuidof(ID3D11Texture2D),dst.put_void(),&origin));
        r.ctx->CopySubresourceRegion(dst.get(),0,origin.x,origin.y,0,src.get(),0,nullptr);
        dst=nullptr;
        check_hresult(surface->EndDraw());
        check_hresult(visual->SetOffsetX(float(pos.left-GetSystemMetrics(SM_XVIRTUALSCREEN))));
        check_hresult(visual->SetOffsetY(float(pos.top-GetSystemMetrics(SM_YVIRTUALSCREEN))));
        if(!shown){check_hresult(r.output->SetRoot(nullptr));shown=true;}
        check_hresult(r.comp->Commit());
        ++frames;
    }
    ~Drag(){
        if(shown){
            r.output->SetRoot(r.root.get());
            output->SetRoot(nullptr);
            r.comp->Commit();
        }
        if(proxy)DestroyWindow(proxy);
    }
};
