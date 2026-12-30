#pragma once
#include <richedit.h>
#include <textserv.h>
#include <imm.h>
#include <tom.h>

struct Editor final : ITextHost2 {
    HWND hwnd{};
    HMODULE module{};
    com_ptr<ITextServices2> service;
    com_ptr<ITextDocument> document;
    CHARFORMAT2W font{};
    PARAFORMAT2 paragraph{};
    RECT bounds{}, caret{};
    bool visible{}, blink{}, dirty{}, loading{}, composing{};
    ULONG refs=1;
    const IID& iid(const char* name) {
        auto id=reinterpret_cast<const IID*>(GetProcAddress(module,name));
        if(!id) throw winrt::hresult_error(E_NOINTERFACE);
        return *id;
    }
    void init(HWND window){
        hwnd=window;
        module=LoadLibraryExW(L"msftedit.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
        auto create=reinterpret_cast<PCreateTextServices>(GetProcAddress(module,"CreateTextServices"));
        if(!create) throw winrt::hresult_error(E_NOINTERFACE);
        font.cbSize=sizeof(font);
        font.dwMask=CFM_FACE|CFM_SIZE|CFM_COLOR|CFM_CHARSET;
        font.yHeight=207;
        font.dwEffects=CFE_AUTOCOLOR;
        font.bCharSet=DEFAULT_CHARSET;
        font.crTextColor=RGB(21,32,48);
        wcscpy_s(font.szFaceName,L"Microsoft YaHei UI");
        paragraph.cbSize=sizeof(paragraph);
        paragraph.dwMask=PFM_ALIGNMENT|PFM_SPACEAFTER;
        paragraph.wAlignment=PFA_LEFT;
        paragraph.dySpaceAfter=105;
        com_ptr<IUnknown> obj;
        check_hresult(create(nullptr,this,obj.put()));
        check_hresult(obj->QueryInterface(iid("IID_ITextServices2"),service.put_void()));
        obj->QueryInterface(__uuidof(ITextDocument),document.put_void());
        check_hresult(service->OnTxInPlaceActivate(&bounds));
        send(EM_SETEVENTMASK,0,ENM_CHANGE);
    }
    void close(){
        document=nullptr;
        if(service) {service->OnTxUIDeactivate();service->OnTxInPlaceDeactivate();service=nullptr;}
        if(module){FreeLibrary(module);module=nullptr;}
    }
    LRESULT send(UINT msg,WPARAM wp=0,LPARAM lp=0){
        LRESULT result{};
        if(service) service->TxSendMessage(msg,wp,lp,&result);
        return result;
    }
    void resize(int w,int h,float scale,float hover=0) {
        auto pad=LONG(28*scale);
        auto top=LONG((28+26*hover)*scale);
        bounds={pad,top,w-pad,std::max(top,h-LONG((26+40*hover)*scale))};
        if(service) service->OnTxPropertyBitsChange(TXTBIT_CLIENTRECTCHANGE,0);
    }
    void invalidate(){InvalidateRect(hwnd,nullptr,FALSE);}
    // Query a range without moving the selection or disturbing the IME.
    bool codeAt(long index){
        if(!document)return false;
        com_ptr<ITextRange> range;
        com_ptr<ITextFont> format;
        float size{};
        return SUCCEEDED(document->Range(index,index+1,range.put()))&&range&&
            SUCCEEDED(range->GetFont(format.put()))&&format&&
            SUCCEEDED(format->GetSize(&size))&&size>=9.25f&&size<=9.55f;
    }
    unsigned activeFormats(){
        CHARFORMAT2W cf{};cf.cbSize=sizeof(cf);
        send(EM_GETCHARFORMAT,SCF_SELECTION,LPARAM(&cf));
        unsigned active=cf.dwEffects&cf.dwMask&15;
        if(cf.yHeight>=245)active|=64;
        if(cf.yHeight>=185&&cf.yHeight<=191)active|=128;
        DWORD offset{};send(EM_GETSEL,WPARAM(&offset));
        auto line=send(EM_EXLINEFROMCHAR,0,offset);
        auto start=LONG(send(EM_LINEINDEX,line));
        if(start<0)return active;
        wchar_t prefix[3]{};
        TEXTRANGEW text{{start,start+2},prefix};
        send(EM_GETTEXTRANGE,0,LPARAM(&text));
        if(prefix[1]==L' '){
            if(prefix[0]==L'☐'||prefix[0]==L'☑')active|=16;
            if(prefix[0]==L'•')active|=32;
        }
        return active;
    }
    void draw(ID2D1RenderTarget* rt,ID2D1SolidColorBrush* ink){
        if(bounds.bottom<=bounds.top)return;
        RECTL rect{bounds.left,bounds.top,bounds.right,bounds.bottom};
        float dpi=float(GetDpiForWindow(hwnd));
        rt->SetDpi(dpi,dpi);
        check_hresult(service->TxDrawD2D(rt,&rect,&bounds,TXTVIEW_ACTIVE));
        rt->SetDpi(96,96);
        if(visible&&blink&&GetFocus()==hwnd)
            rt->FillRectangle(D2D1::RectF(float(caret.left),float(caret.top),float(caret.right),float(caret.bottom)),ink);
    }
    // The owner outlives the in-place service and all callbacks, on one STA.
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id,void** out) override {
        if(!out) return E_POINTER;
        *out=nullptr;
        if(id!=IID_IUnknown && id!=iid("IID_ITextHost") && id!=iid("IID_ITextHost2")) return E_NOINTERFACE;
        *out=static_cast<ITextHost2*>(this);AddRef();return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override {return ++refs;}
    ULONG STDMETHODCALLTYPE Release() override {return --refs;}
    HDC TxGetDC() override {return GetDC(hwnd);}
    INT TxReleaseDC(HDC dc) override {return ReleaseDC(hwnd,dc);}
    BOOL TxShowScrollBar(INT,BOOL) override {return FALSE;}
    BOOL TxEnableScrollBar(INT,INT) override {return FALSE;}
    BOOL TxSetScrollRange(INT,LONG,INT,BOOL) override {return FALSE;}
    BOOL TxSetScrollPos(INT,INT,BOOL) override {return FALSE;}
    void TxInvalidateRect(LPCRECT,BOOL) override {invalidate();}
    void TxViewChange(BOOL) override {invalidate();}
    BOOL TxCreateCaret(HBITMAP,int w,int h) override {
        caret={0,0,std::max(1,w),h};return CreateCaret(hwnd,nullptr,w,h);
    }
    BOOL TxSetCaretPos(int x,int y) override {
        OffsetRect(&caret,x-caret.left,y-caret.top);blink=true;invalidate();return SetCaretPos(x,y);
    }
    BOOL TxShowCaret(BOOL show) override {visible=blink=show;invalidate();return TRUE;}
    BOOL TxSetTimer(UINT id,UINT ms) override {return SetTimer(hwnd,id,ms,nullptr)!=0;}
    void TxKillTimer(UINT id) override {KillTimer(hwnd,id);}
    void TxScrollWindowEx(INT,INT,LPCRECT,LPCRECT,HRGN,LPRECT,UINT) override {invalidate();}
    void TxSetCapture(BOOL on) override {if(on) SetCapture(hwnd);else ReleaseCapture();}
    void TxSetFocus() override {SetFocus(hwnd);}
    void TxSetCursor(HCURSOR c,BOOL) override {SetCursor(c);}
    BOOL TxScreenToClient(LPPOINT p) override {return ScreenToClient(hwnd,p);}
    BOOL TxClientToScreen(LPPOINT p) override {return ClientToScreen(hwnd,p);}
    HRESULT TxActivate(LONG* old) override {if(old)*old=0;return S_OK;}
    HRESULT TxDeactivate(LONG) override {return S_OK;}
    HRESULT TxGetClientRect(LPRECT r) override {*r=bounds;return S_OK;}
    HRESULT TxGetViewInset(LPRECT r) override {*r={};return S_OK;}
    HRESULT TxGetCharFormat(const CHARFORMATW** f) override {*f=&font;return S_OK;}
    HRESULT TxGetParaFormat(const PARAFORMAT** f) override {*f=&paragraph;return S_OK;}
    COLORREF TxGetSysColor(int i) override {return i==COLOR_WINDOWTEXT?font.crTextColor:GetSysColor(i);}
    HRESULT TxGetBackStyle(TXTBACKSTYLE* s) override {*s=TXTBACK_TRANSPARENT;return S_OK;}
    HRESULT TxGetMaxLength(DWORD* n) override {*n=1000000;return S_OK;}
    HRESULT TxGetScrollBars(DWORD* flags) override {*flags=ES_AUTOVSCROLL;return S_OK;}
    HRESULT TxGetPasswordChar(TCHAR* c) override {*c=0;return S_OK;}
    HRESULT TxGetAcceleratorPos(LONG* p) override {*p=-1;return S_OK;}
    HRESULT TxGetExtent(LPSIZEL p) override {
        int dpi=GetDpiForWindow(hwnd);
        *p={MulDiv(bounds.right-bounds.left,2540,dpi),MulDiv(bounds.bottom-bounds.top,2540,dpi)};return S_OK;
    }
    HRESULT OnTxCharFormatChange(const CHARFORMATW*) override {return S_OK;}
    HRESULT OnTxParaFormatChange(const PARAFORMAT*) override {return S_OK;}
    HRESULT TxGetPropertyBits(DWORD mask,DWORD* bits) override {
        *bits=mask&(TXTBIT_RICHTEXT|TXTBIT_MULTILINE|TXTBIT_WORDWRAP|TXTBIT_D2DDWRITE|TXTBIT_HIDESELECTION|TXTBIT_SAVESELECTION);
        return S_OK;
    }
    HRESULT TxNotify(DWORD code,void*) override {
        if(code==EN_CHANGE&&!loading){dirty=true;PostMessage(hwnd,WM_APP+21,0,0);SetTimer(hwnd,0x7301,700,nullptr);}
        return S_OK;
    }
    HIMC TxImmGetContext() override {return ImmGetContext(hwnd);}
    void TxImmReleaseContext(HIMC c) override {ImmReleaseContext(hwnd,c);}
    HRESULT TxGetSelectionBarWidth(LONG* w) override {*w=0;return S_OK;}
    BOOL TxIsDoubleClickPending() override {return FALSE;}
    HRESULT TxGetWindow(HWND* w) override {*w=hwnd;return S_OK;}
    HRESULT TxSetForegroundWindow() override {SetForegroundWindow(hwnd);return S_OK;}
    HPALETTE TxGetPalette() override {return nullptr;}
    HRESULT TxGetEastAsianFlags(LONG* flags) override {*flags=0;return S_OK;}
    HCURSOR TxSetCursor2(HCURSOR c,BOOL) override {return SetCursor(c);}
    void TxFreeTextServicesNotification() override {}
    HRESULT TxGetEditStyle(DWORD,DWORD* s) override {*s=0;return S_OK;}
    HRESULT TxGetWindowStyles(DWORD* s,DWORD* ex) override {*s=ES_MULTILINE|ES_AUTOVSCROLL;*ex=0;return S_OK;}
    HRESULT TxShowDropCaret(BOOL,HDC,LPCRECT) override {return E_NOTIMPL;}
    HRESULT TxDestroyCaret() override {visible=false;DestroyCaret();return S_OK;}
    HRESULT TxGetHorzExtent(LONG* w) override {*w=bounds.right-bounds.left;return S_OK;}
};
