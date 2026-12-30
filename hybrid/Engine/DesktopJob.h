#pragma once
// WorkerW and Progman are not ordinary WGC targets. Print only the shell
// surface (never the composited screen) on a worker. The job owns all its
// memory and has no pointer to the host, renderer or GPU.
struct DesktopJob {
    HWND shell{};
    RECT area{},bounds{};
    std::vector<DWORD> pixels;
    std::atomic<bool> done{};
    bool ok{};

    bool read(){
        RECT hit{};
        if(!IntersectRect(&hit,&area,&bounds))return false;
        int w=area.right-area.left,h=area.bottom-area.top;
        int x=hit.left-bounds.left,y=hit.top-bounds.top;
        int cx=hit.right-hit.left,cy=hit.bottom-hit.top;
        // PrintWindow resets the DC origin. Use a temporary compatible
        // bitmap up to the far edge and keep only the note-sized DIB.
        if((UINT64)(x+cx)*(y+cy)>64000000)return false;
        pixels.resize(size_t(w)*h);
        BITMAPINFO info{};
        info.bmiHeader={sizeof(BITMAPINFOHEADER),w,-h,1,32,BI_RGB};
        HDC display=GetDC(nullptr);
        if(!display)return false;
        HDC full=CreateCompatibleDC(display),tile=CreateCompatibleDC(display);
        HBITMAP bitmap=CreateCompatibleBitmap(display,x+cx,y+cy);
        void* data{};
        HBITMAP dib=CreateDIBSection(display,&info,DIB_RGB_COLORS,&data,nullptr,0);
        ReleaseDC(nullptr,display);
        auto a=full&&bitmap?SelectObject(full,bitmap):nullptr;
        auto b=tile&&dib?SelectObject(tile,dib):nullptr;
        bool success=a&&b&&IsWindow(shell)&&PrintWindow(shell,full,PW_RENDERFULLCONTENT)&&
            BitBlt(tile,hit.left-area.left,hit.top-area.top,cx,cy,full,x,y,SRCCOPY);
        if(success){
            GdiFlush();
            auto src=static_cast<DWORD*>(data);
            for(size_t i=0;i<pixels.size();++i)pixels[i]=src[i]|0xff000000u;
        }
        if(a)SelectObject(full,a);
        if(b)SelectObject(tile,b);
        if(bitmap)DeleteObject(bitmap);
        if(dib)DeleteObject(dib);
        if(full)DeleteDC(full);
        if(tile)DeleteDC(tile);
        return success;
    }
    static void CALLBACK run(PTP_CALLBACK_INSTANCE,void* context) noexcept {
        std::unique_ptr<std::shared_ptr<DesktopJob>> holder(static_cast<std::shared_ptr<DesktopJob>*>(context));
        auto& job=**holder;
        try{job.ok=job.read();}catch(...){job.ok=false;}
        job.done=true;
    }
    static std::shared_ptr<DesktopJob> start(HWND shell,RECT bounds,RECT area){
        auto job=std::make_shared<DesktopJob>();
        job->shell=shell;job->bounds=bounds;job->area=area;
        auto owner=new std::shared_ptr<DesktopJob>(job);
        if(!TrySubmitThreadpoolCallback(run,owner,nullptr)){delete owner;return {};}
        return job;
    }
};
