#pragma once
#include <wincodec.h>
#include <commdlg.h>
#include <shellapi.h>

// Inline pictures have their own paragraph. The private-use ID
// run survives RichEdit undo/redo and RTF, without activating embedded OLE.
struct Pictures {
    struct Entry {
        std::wstring token;
        std::wstring path;
        int offset=-1;
        com_ptr<IWICBitmapSource> source;
        com_ptr<ID2D1Bitmap> bitmap;
        D2D1_RECT_F rect{};
    };
    std::vector<Entry> entries;
    int hovered=-1;
    int hit(POINT p)const{
        for(size_t i=0;i<entries.size();++i){
            auto& e=entries[i];auto r=e.rect;
            if(e.offset>=0&&p.x>=r.left&&p.x<r.right&&p.y>=r.top&&p.y<r.bottom)return int(i);
        }
        return -1;
    }
    com_ptr<IWICImagingFactory> factory;
    struct Marker { int offset; wchar_t symbol; };
    std::vector<Marker> markers;
    bool stale=true;
    void reset(){for(auto& e:entries)e.bitmap=nullptr;}
    void import(Editor& edit,const wchar_t* file,const wchar_t* dest,const wchar_t* token,bool restore){
        if(!factory)check_hresult(CoCreateInstance(CLSID_WICImagingFactory,nullptr,CLSCTX_INPROC_SERVER,
            __uuidof(IWICImagingFactory),factory.put_void()));
        com_ptr<IWICBitmapSource> src;
        if(file){
            com_ptr<IWICBitmapDecoder> decoder;
            check_hresult(factory->CreateDecoderFromFilename(file,nullptr,GENERIC_READ,WICDecodeMetadataCacheOnLoad,decoder.put()));
            com_ptr<IWICBitmapFrameDecode> frame;
            check_hresult(decoder->GetFrame(0,frame.put()));src=frame;
        }else{
            if(!OpenClipboard(edit.hwnd))throw winrt::hresult_error(E_FAIL);
            auto bitmap=static_cast<HBITMAP>(GetClipboardData(CF_BITMAP));
            com_ptr<IWICBitmap> copy;
            HRESULT hr=bitmap?factory->CreateBitmapFromHBITMAP(bitmap,nullptr,WICBitmapIgnoreAlpha,copy.put()):E_FAIL;
            CloseClipboard();check_hresult(hr);src=copy;
        }
        UINT w{},h{};check_hresult(src->GetSize(&w,&h));
        if(!w||!h||uint64_t(w)*h>80000000)throw winrt::hresult_error(E_BOUNDS);
        if(!restore){
            com_ptr<IWICStream> stream;
            check_hresult(factory->CreateStream(stream.put()));
            check_hresult(stream->InitializeFromFilename(dest,GENERIC_WRITE));
            com_ptr<IWICBitmapEncoder> enc;
            check_hresult(factory->CreateEncoder(GUID_ContainerFormatPng,nullptr,enc.put()));
            check_hresult(enc->Initialize(stream.get(),WICBitmapEncoderNoCache));
            com_ptr<IWICBitmapFrameEncode> frame;
            check_hresult(enc->CreateNewFrame(frame.put(),nullptr));
            check_hresult(frame->Initialize(nullptr));
            check_hresult(frame->SetSize(w,h));
            auto format=GUID_WICPixelFormat32bppBGRA;
            check_hresult(frame->SetPixelFormat(&format));
            check_hresult(frame->WriteSource(src.get(),nullptr));
            check_hresult(frame->Commit());check_hresult(enc->Commit());
        }
        double ratio=std::min({1.,1200./w,1200./h});
        com_ptr<IWICBitmapScaler> scaler;
        check_hresult(factory->CreateBitmapScaler(scaler.put()));
        check_hresult(scaler->Initialize(src.get(),std::max(1u,UINT(w*ratio)),std::max(1u,UINT(h*ratio)),WICBitmapInterpolationModeFant));
        com_ptr<IWICFormatConverter> converter;
        check_hresult(factory->CreateFormatConverter(converter.put()));
        check_hresult(converter->Initialize(scaler.get(),GUID_WICPixelFormat32bppPBGRA,WICBitmapDitherTypeNone,nullptr,0,WICBitmapPaletteTypeCustom));
        com_ptr<IWICBitmap> cached;
        check_hresult(factory->CreateBitmapFromSource(converter.get(),WICBitmapCacheOnLoad,cached.put()));
        Entry e;e.token=token;e.path=dest;e.source=cached;
        entries.push_back(std::move(e));stale=true;
        if(!restore){
            DWORD start=0;edit.send(EM_GETSEL,WPARAM(&start));
            if(!edit.loading&&edit.document){
                com_ptr<ITextRange> range;
                long finish{},delta{};
                if(SUCCEEDED(edit.document->Range(start,start,range.put()))&&range&&
                   SUCCEEDED(range->EndOf(tomParagraph,tomMove,&delta))&&SUCCEEDED(range->GetEnd(&finish))){
                    start=DWORD(std::max(0L,finish-1));
                    edit.send(EM_SETSEL,start,start);
                }
            }
            std::wstring insert=(start?L"\r":L"")+std::wstring(token)+L"\r";
            edit.send(EM_REPLACESEL,TRUE,LPARAM(insert.c_str()));
            DWORD a=0;edit.send(EM_GETSEL,WPARAM(&a));
            if(a>0){
                edit.send(EM_SETSEL,a-1-wcslen(token),a-1);
                CHARFORMAT2W cf{};cf.cbSize=sizeof(cf);cf.dwMask=CFM_SIZE;cf.yHeight=20;
                edit.send(EM_SETCHARFORMAT,SCF_SELECTION,LPARAM(&cf));
                PARAFORMAT2 fmt{};fmt.cbSize=sizeof(fmt);fmt.dwMask=PFM_LINESPACING|PFM_STARTINDENT|PFM_RIGHTINDENT;
                fmt.bLineSpacingRule=4;fmt.dyLineSpacing=LONG((std::min(200.,288.*h/w)+10)*15);
                edit.send(EM_SETPARAFORMAT,0,LPARAM(&fmt));
                edit.send(EM_SETSEL,a,a);
                edit.send(EM_SETCHARFORMAT,SCF_SELECTION,LPARAM(&edit.font));
                if(!edit.loading)edit.send(EM_SCROLLCARET);
            }
        }
        edit.invalidate();
    }
    std::vector<std::pair<int,int>> codeLines;
    void underlay(Editor& edit,ID2D1RenderTarget* rt,float dpi,ID2D1SolidColorBrush* brush,bool light){
        if(stale){
            std::wstring text(edit.send(WM_GETTEXTLENGTH)+1,0);
            GETTEXTEX gt{DWORD(text.size()*2),GT_DEFAULT,1200,nullptr,nullptr};
            edit.send(EM_GETTEXTEX,WPARAM(&gt),LPARAM(text.data()));
            markers.clear();
            codeLines.clear();
            for(size_t i=0;i+1<text.size();++i){
                if(i&&text[i-1]!=L'\r')continue;
                if(edit.codeAt(int(i))){
                    auto end=text.find(L'\r',i);
                    codeLines.emplace_back(int(i),int(end==std::wstring::npos?wcslen(text.c_str()):end));
                }
                if(text[i+1]==L' '&&(text[i]==L'☐'||text[i]==L'☑'||text[i]==L'•'))
                    markers.push_back({int(i),text[i]});
            }
            for(auto& e:entries){auto i=text.find(e.token);e.offset=i==std::wstring::npos?-1:int(i);}
            stale=false;
        }
        if(codeLines.empty())return;
        auto b=edit.bounds;
        auto prior=brush->GetColor();
        rt->PushAxisAlignedClip({float(b.left),float(b.top),float(b.right),float(b.bottom)},D2D1_ANTIALIAS_MODE_ALIASED);
        for(auto [start,end]:codeLines){
            POINTL first{},last{};
            edit.send(EM_POSFROMCHAR,WPARAM(&first),start);
            edit.send(EM_POSFROMCHAR,WPARAM(&last),end);
            auto box=D2D1::RoundedRect({b.left+dpi,first.y-3*dpi,b.right-dpi,last.y+24*dpi},9*dpi,9*dpi);
            brush->SetColor(D2D1::ColorF(light?0x38bdf8:0x0a84ff,light?.14f:.11f));
            rt->FillRoundedRectangle(box,brush);
            brush->SetColor(D2D1::ColorF(light?0x38bdf8:0x0a84ff,light?.27f:.2f));
            rt->DrawRoundedRectangle(box,brush,dpi);
        }
        rt->PopAxisAlignedClip();
        brush->SetColor(prior);
    }
    void draw(Editor& edit,ID2D1RenderTarget* rt,float dpi,ID2D1SolidColorBrush* brush){
        if(entries.empty()&&markers.empty())return;
        auto b=edit.bounds;
        rt->PushAxisAlignedClip({float(b.left),float(b.top),float(b.right),float(b.bottom)},D2D1_ANTIALIAS_MODE_ALIASED);
        auto color=brush->GetColor();
        for(auto m:markers){
            POINTL pt{};
            if(edit.send(EM_POSFROMCHAR,WPARAM(&pt),m.offset+1)<0)continue;
            float x=b.left+8*dpi,y=pt.y+10*dpi;
            if(y+8*dpi<b.top||y-8*dpi>b.bottom)continue;
            bool done=m.symbol==L'☑';
            brush->SetColor(D2D1::ColorF(done?0x0a84ff:0x94a3b8));
            auto circle=D2D1::Ellipse({x,y},7.3f*dpi,7.3f*dpi);
            if(done){
                rt->FillEllipse(circle,brush);
                brush->SetColor(D2D1::ColorF(0xffffff));
                rt->DrawLine({x-3*dpi,y},{x-dpi,y+2*dpi},brush,1.25f*dpi);
                rt->DrawLine({x-dpi,y+2*dpi},{x+3*dpi,y-2*dpi},brush,1.25f*dpi);
            }else if(m.symbol==L'•')rt->FillEllipse(D2D1::Ellipse({x,y},2.5f*dpi,2.5f*dpi),brush);
            else rt->DrawEllipse(circle,brush,1.25f*dpi);
        }
        brush->SetColor(color);
        for(auto& e:entries){
            e.rect={};
            if(e.offset<0)continue;
            POINTL pt{};
            if(edit.send(EM_POSFROMCHAR,WPARAM(&pt),e.offset)<0)continue;
            if(!e.bitmap&&FAILED(rt->CreateBitmapFromWicBitmap(e.source.get(),nullptr,e.bitmap.put())))continue;
            auto size=e.bitmap->GetPixelSize();
            float scale=std::min({(b.right-b.left)/float(size.width),dpi*288/size.width,dpi*200/size.height});
            float bottom=pt.y+size.height*scale+7*dpi;
            e.rect={float(b.left),bottom-size.height*scale,b.left+size.width*scale,bottom};
            rt->DrawBitmap(e.bitmap.get(),e.rect);
            if(hovered==int(&e-entries.data())){
                float x=e.rect.right-14*dpi,y=e.rect.top+14*dpi;
                brush->SetColor(D2D1::ColorF(0x0f172a,.72f));
                rt->FillEllipse({{x,y},10*dpi,10*dpi},brush);
                brush->SetColor(D2D1::ColorF(0xffffff));
                float d=3.5f*dpi;
                rt->DrawLine({x-d,y-d},{x+d,y+d},brush,dpi);
                rt->DrawLine({x-d,y+d},{x+d,y-d},brush,dpi);
                brush->SetColor(color);
            }
        }
        rt->PopAxisAlignedClip();
    }
    // A static, premultiplied overlay keeps the desktop visible through the
    // backdrop. No capture session or permanent full-screen texture is needed.
    static LRESULT CALLBACK previewProc(HWND window,UINT msg,WPARAM w,LPARAM l) noexcept{
        if((msg==WM_KEYDOWN&&w==VK_ESCAPE)||msg==WM_LBUTTONDOWN||msg==WM_RBUTTONDOWN){
            DestroyWindow(window);return 0;
        }
        return DefWindowProc(window,msg,w,l);
    }
    struct OverlayBitmap {
        HDC dc=CreateCompatibleDC(nullptr);
        HBITMAP pixels{};
        HGDIOBJ original{};
        ~OverlayBitmap(){
            if(original)SelectObject(dc,original);
            if(pixels)DeleteObject(pixels);
            if(dc)DeleteDC(dc);
        }
    };
    void preview(HWND owner,Entry& item){
        WNDCLASS wc{};wc.hInstance=GetModuleHandle(nullptr);wc.lpfnWndProc=previewProc;
        wc.lpszClassName=L"GlassNote.Hybrid.Preview";wc.hCursor=LoadCursor(nullptr,IDC_ARROW);
        if(!RegisterClass(&wc)&&GetLastError()!=ERROR_CLASS_ALREADY_EXISTS)return;
        MONITORINFO info{sizeof(info)};
        if(!GetMonitorInfo(MonitorFromWindow(owner,MONITOR_DEFAULTTONEAREST),&info))return;
        auto r=info.rcMonitor;
        SIZE size{r.right-r.left,r.bottom-r.top};
        HWND view=CreateWindowEx(WS_EX_LAYERED|WS_EX_TOOLWINDOW|WS_EX_TOPMOST,wc.lpszClassName,L"图片预览",WS_POPUP,
            r.left,r.top,size.cx,size.cy,owner,nullptr,wc.hInstance,nullptr);
        if(!view)return;
        try{
            OverlayBitmap image;
            BITMAPINFO format{};auto& h=format.bmiHeader;
            h.biSize=sizeof(h);h.biWidth=size.cx;h.biHeight=-size.cy;h.biPlanes=1;h.biBitCount=32;h.biCompression=BI_RGB;
            void* memory{};
            image.pixels=CreateDIBSection(image.dc,&format,DIB_RGB_COLORS,&memory,nullptr,0);
            if(!image.pixels||!image.dc)throw winrt::hresult_error(E_OUTOFMEMORY);
            image.original=SelectObject(image.dc,image.pixels);
            com_ptr<ID2D1Factory> d2d;
            check_hresult(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED,d2d.put()));
            com_ptr<ID2D1DCRenderTarget> rt;
            float dpi=float(GetDpiForWindow(owner));
            auto properties=D2D1::RenderTargetProperties(D2D1_RENDER_TARGET_TYPE_SOFTWARE,
                D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM,D2D1_ALPHA_MODE_PREMULTIPLIED),dpi,dpi);
            check_hresult(d2d->CreateDCRenderTarget(&properties,rt.put()));
            RECT bounds{0,0,size.cx,size.cy};
            check_hresult(rt->BindDC(image.dc,&bounds));
            auto screen=rt->GetSize();
            float maxWidth=std::max(1.f,std::min(screen.width-124,1400.f));
            float maxHeight=std::max(1.f,std::min(screen.height-124,860.f));
            com_ptr<IWICBitmapSource> src=item.source;
            // Decode at display size on demand. Oversized originals never
            // become persistent full-resolution Direct2D resources.
            com_ptr<IWICBitmapDecoder> decoder;
            if(SUCCEEDED(factory->CreateDecoderFromFilename(item.path.c_str(),nullptr,GENERIC_READ,WICDecodeMetadataCacheOnLoad,decoder.put()))){
                com_ptr<IWICBitmapFrameDecode> frame;
                check_hresult(decoder->GetFrame(0,frame.put()));
                UINT w{},height{};check_hresult(frame->GetSize(&w,&height));
                if(!w||!height||uint64_t(w)*height>80000000)throw winrt::hresult_error(E_BOUNDS);
                float factor=std::min({1.f,maxWidth*dpi/(96*w),maxHeight*dpi/(96*height)});
                com_ptr<IWICBitmapScaler> scaler;
                check_hresult(factory->CreateBitmapScaler(scaler.put()));
                check_hresult(scaler->Initialize(frame.get(),std::max(1u,UINT(w*factor)),std::max(1u,UINT(height*factor)),WICBitmapInterpolationModeFant));
                com_ptr<IWICFormatConverter> converted;
                check_hresult(factory->CreateFormatConverter(converted.put()));
                check_hresult(converted->Initialize(scaler.get(),GUID_WICPixelFormat32bppPBGRA,WICBitmapDitherTypeNone,nullptr,0,WICBitmapPaletteTypeCustom));
                src=converted;
            }
            com_ptr<ID2D1Bitmap> bitmap;
            check_hresult(rt->CreateBitmapFromWicBitmap(src.get(),nullptr,bitmap.put()));
            auto sz=bitmap->GetPixelSize();
            float scale=std::min({1.f,maxWidth/sz.width,maxHeight/sz.height});
            float x=(screen.width-scale*sz.width)/2,y=(screen.height-scale*sz.height)/2;
            float right=screen.width-x,bottom=screen.height-y;
            com_ptr<ID2D1SolidColorBrush> ink;
            check_hresult(rt->CreateSolidColorBrush(D2D1::ColorF(0x121b2a,.88f),ink.put()));
            com_ptr<ID2D1RoundedRectangleGeometry> clip;
            auto rect=D2D1::RectF(x,y,right,bottom);
            check_hresult(d2d->CreateRoundedRectangleGeometry(D2D1::RoundedRect(rect,16,16),clip.put()));
            com_ptr<ID2D1Layer> layer;
            check_hresult(rt->CreateLayer(layer.put()));
            rt->BeginDraw();
            rt->Clear(D2D1::ColorF(0x050810,.667f));
            auto panel=D2D1::RoundedRect({x-14,y-14,right+14,bottom+14},26,26);
            rt->FillRoundedRectangle(panel,ink.get());
            ink->SetColor(D2D1::ColorF(0xffffff,.5f));
            rt->DrawRoundedRectangle(panel,ink.get(),1);
            rt->PushLayer(D2D1::LayerParameters(rect,clip.get()),layer.get());
            rt->DrawBitmap(bitmap.get(),rect);
            rt->PopLayer();
            float cx=right-22,cy=y+22;
            ink->SetColor(D2D1::ColorF(0x0f172a,.72f));
            rt->FillEllipse({{cx,cy},17,17},ink.get());
            ink->SetColor(D2D1::ColorF(0xffffff));
            rt->DrawLine({cx-5,cy-5},{cx+5,cy+5},ink.get(),1.6f);
            rt->DrawLine({cx-5,cy+5},{cx+5,cy-5},ink.get(),1.6f);
            check_hresult(rt->EndDraw());
            POINT pos{r.left,r.top},zero{};
            BLENDFUNCTION alpha{AC_SRC_OVER,0,255,AC_SRC_ALPHA};
            if(!UpdateLayeredWindow(view,nullptr,&pos,&size,image.dc,&zero,0,&alpha,ULW_ALPHA))winrt::throw_last_error();
            ShowWindow(view,SW_SHOW);SetFocus(view);
        }catch(...){
            DestroyWindow(view);
            MessageBox(owner,L"无法载入图片预览。",L"GlassNote",MB_ICONWARNING);
        }
    }
    bool click(Editor& e,POINT p,bool menu=false){
        for(auto& item:entries)if(item.offset>=0&&p.x>=item.rect.left&&p.x<item.rect.right&&p.y>=item.rect.top&&p.y<item.rect.bottom){
            if(!menu){
                float scale=GetDpiForWindow(e.hwnd)/96.f;
                if(hovered==int(&item-entries.data())&&p.x>item.rect.right-25*scale&&p.y<item.rect.top+25*scale){
                    e.send(EM_SETSEL,item.offset,item.offset+item.token.size()+1);
                    e.send(EM_REPLACESEL,TRUE,LPARAM(L""));stale=true;hovered=-1;
                }else preview(e.hwnd,item);
                return true;
            }
            HMENU m=CreatePopupMenu();
            AppendMenu(m,MF_STRING,1,L"查看原图");
            AppendMenu(m,MF_STRING,2,L"移除图片");
            ClientToScreen(e.hwnd,&p);
            int id=TrackPopupMenu(m,TPM_RETURNCMD,p.x,p.y,0,e.hwnd,nullptr);DestroyMenu(m);
            if(id==1)ShellExecute(e.hwnd,L"open",item.path.c_str(),nullptr,nullptr,SW_SHOW);
            if(id==2){e.send(EM_SETSEL,item.offset,item.offset+item.token.size()+1);e.send(EM_REPLACESEL,TRUE,LPARAM(L""));stale=true;}
            return true;
        }
        return false;
    }
};
