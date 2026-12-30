#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <windowsx.h>
#include <ole2.h>
#include <d3d11.h>
#include <d2d1.h>
#include <dcomp.h>
#include <dxgi1_3.h>
#include <dxgi1_5.h>
#include <algorithm>
#include <cmath>
#include "Capture.h"
#include "Editor.h"
#include "Renderer.h"
#include "Drag.h"
#include "Shell.h"

// This boundary carries edit commands, settings and counters only.
struct Stats {unsigned draws,updates,wgcFrames,dragFrames,windows,layers,opened,errors;};
struct Host {
    int index{};
    bool closed{};
    bool collapsed{};
    int expandedHeight{};
    static inline int documents{};
    static inline int requested=-1;
    static inline bool multiTest{};
    Editor editor;
    Renderer renderer;
    std::unique_ptr<Drag> drag;
    bool replay{};
    unsigned dragFrames{};
    ULONGLONG dragStart{};
    Recipe* recipes{};
    Callback callback{};
    HWND hwnd{};
    int style{}, seconds{}, elapsed{};
    bool pinned{},ready{},moving{};
    HRESULT failure{};
    #include "HostActions.inl"
    void fold(){
        clearHint();
        RECT r{};GetWindowRect(hwnd,&r);
        if(!collapsed){expandedHeight=r.bottom-r.top;expandedWidth=r.right-r.left;}
        collapsed=!collapsed;
        ui.collapsed=collapsed;ui.palette=false;
        ui.hover=false;ui.fade=0;
        callback(this,12,0);
        if(collapsed)editor.send(WM_KILLFOCUS);
        SetWindowPos(hwnd,nullptr,0,0,collapsed?MulDiv(320,GetDpiForWindow(hwnd),96):expandedWidth,collapsed?MulDiv(62,GetDpiForWindow(hwnd),96):expandedHeight,
            SWP_NOMOVE|SWP_NOZORDER|SWP_NOACTIVATE);
        if(!collapsed&&GetFocus()==hwnd)editor.send(WM_SETFOCUS);
        editor.invalidate();
    }
    void beginDrag(){
        renderer.resolve();
        drag=std::make_unique<Drag>(renderer);
        drag->begin();
        moving=true;
        if(!replay)SetCapture(hwnd);
        dragStart=GetTickCount64();
    }
    void endDrag(){
        if(!drag)return;
        auto pos=drag->last;
        dragFrames+=drag->frames;
        if(drag->shown){
            SetWindowPos(hwnd,nullptr,pos.left,pos.top,0,0,SWP_NOSIZE|SWP_NOZORDER|SWP_NOACTIVATE);
            renderer.paint(editor,pinned);
        }
        drag.reset();
        if(GetCapture()==hwnd)ReleaseCapture();
        renderer.layout.clear();renderer.live=false;renderer.queued=false;moving=false;
        renderer.refresh(true);
        if(!seconds)SetTimer(hwnd,0x7307,500,nullptr);
    }
    void resize(){
        RECT r{};
        GetClientRect(hwnd,&r);
        if(!r.right||!r.bottom||IsIconic(hwnd))return;
        auto scale=GetDpiForWindow(hwnd)/96.f;
        renderer.resize(r.right,r.bottom,scale);
        renderer.material(recipes[style]);
        editor.resize(r.right,r.bottom,scale,ui.fade);
        editor.invalidate();
    }
    void restyle(int index){
        style=ui.style=index;
        renderer.material(recipes[index]);
        renderer.contrast(editor);
        editor.invalidate();
    }
    void menu(){
        auto m=CreatePopupMenu();
        AppendMenu(m,MF_STRING,3,L"新建便签   Ctrl+N");
        auto list=CreatePopupMenu();
        for(int n=0;n<documents;n++){
            if(callback(this,8,n)<0)continue;
            auto label=L"便签 "+std::to_wstring(n+1);
            AppendMenu(list,MF_STRING|(index==n?MF_CHECKED:0),100+n,label.c_str());
        }
        AppendMenu(m,MF_POPUP,reinterpret_cast<UINT_PTR>(list),L"打开便签");
        AppendMenu(m,MF_SEPARATOR,0,nullptr);
        auto names={L"Clear",L"Regular",L"Amber",L"Frosted",L"Dark",L"Lens"};
        int i=0;
        for(auto name:names) { AppendMenu(m,MF_STRING|(style==i?MF_CHECKED:0),10+i,name);++i; }
        AppendMenu(m,MF_SEPARATOR,0,nullptr);
        AppendMenu(m,MF_STRING|(pinned?MF_CHECKED:0),1,L"置顶");
        AppendMenu(m,MF_STRING,4,collapsed?L"展开":L"折叠");
        AppendMenu(m,MF_STRING,2,L"保存并关闭   Alt+F4");
        POINT p{};GetCursorPos(&p);
        int id=TrackPopupMenu(m,TPM_RETURNCMD|TPM_RIGHTBUTTON,p.x,p.y,0,hwnd,nullptr);
        DestroyMenu(m);
        if(id==2) PostMessage(hwnd,WM_CLOSE,0,0);
        if(id==3)requested=documents;
        if(id==4)fold();
        if(id>=100)requested=id-100;
        if(id>=10&&id<16)restyle(id-10);
        if(id==1){
            pinned=!pinned;
            SetWindowPos(hwnd,pinned?HWND_TOPMOST:HWND_NOTOPMOST,0,0,0,0,SWP_NOSIZE|SWP_NOMOVE);
            editor.invalidate();
        }
        if(id) callback(this,2,style);
    }
    LRESULT process(UINT msg,WPARAM w,LPARAM l){
        if(!ready) return DefWindowProc(hwnd,msg,w,l);
        if(msg==WM_LBUTTONDOWN||msg==WM_RBUTTONDOWN||msg==WM_MOUSEWHEEL||
           msg==WM_NCLBUTTONDOWN||msg==WM_CANCELMODE||msg==WM_CAPTURECHANGED||
           msg==WM_KEYDOWN||msg==WM_KILLFOCUS||msg==WM_SIZE||msg==WM_SHOWWINDOW)
            clearHint();
        switch(msg){
        case WM_NCCALCSIZE:return 0;
        case WM_GETMINMAXINFO:{
            int dpi=GetDpiForWindow(hwnd);
            auto limits=reinterpret_cast<MINMAXINFO*>(l);
            limits->ptMinTrackSize={MulDiv(collapsed?320:332,dpi,96),MulDiv(collapsed?62:246,dpi,96)};
            limits->ptMaxTrackSize={MulDiv(1296,dpi,96),MulDiv(1136,dpi,96)};
            return 0;
        }
        case WM_NCHITTEST:{
            POINT p{GET_X_LPARAM(l),GET_Y_LPARAM(l)};
            ScreenToClient(hwnd,&p);
            RECT r{};GetClientRect(hwnd,&r);
            int pad=MulDiv(6,GetDpiForWindow(hwnd),96);
            bool left=p.x<pad,right=p.x>=r.right-pad;
            if(collapsed)return hit(p)?HTCLIENT:HTCAPTION;
            if(p.y<pad)return left?HTTOPLEFT:right?HTTOPRIGHT:HTTOP;
            if(p.y>=r.bottom-pad)return left?HTBOTTOMLEFT:right?HTBOTTOMRIGHT:HTBOTTOM;
            if(left||right)return left?HTLEFT:HTRIGHT;
            if(hit(p))return HTCLIENT;
            return p.y<52*ui.scale?HTCAPTION:HTCLIENT;
        }
        case WM_SETCURSOR:
            if(LOWORD(l)==HTCLIENT){SetCursor(LoadCursor(nullptr,ui.hot||renderer.pictures.hovered>=0?IDC_HAND:IDC_IBEAM));return TRUE;}
            break;
        case WM_NCLBUTTONDBLCLK:if(w==HTCAPTION&&!ui.manage){fold();save();return 0;}break;
        case WM_NCMOUSEMOVE:clearHint();hover(true);break;
        case WM_MOUSELEAVE:clearHint();return 0;
        case WM_MOUSEHOVER:{
            POINT p{GET_X_LPARAM(l),GET_Y_LPARAM(l)};
            if(!moving&&!drag&&ui.hot&&hit(p)==ui.hot&&!(w&(MK_LBUTTON|MK_RBUTTON))){
                ui.hintPoint=p;
                ui.hintVisible=true;
                editor.invalidate();
            }
            return 0;
        }
        case WM_NCLBUTTONDOWN:
            if(w==HTCAPTION&&!drag){
                try{beginDrag();return 0;}
                catch(winrt::hresult_error const&){drag.reset();}
            }
            break;
        case WM_MOUSEMOVE:
            if(drag&&!replay){
                POINT pt{};GetCursorPos(&pt);
                drag->frame(pt.x-drag->cursor.x,pt.y-drag->cursor.y,editor,pinned);
                return 0;
            }
            if(!drag){
                hover(true);
                auto id=hit({GET_X_LPARAM(l),GET_Y_LPARAM(l)});
                auto image=id||ui.manage||collapsed?-1:renderer.pictures.hit({GET_X_LPARAM(l),GET_Y_LPARAM(l)});
                if(renderer.pictures.hovered!=image){renderer.pictures.hovered=image;editor.invalidate();}
                if(ui.hot!=id){
                    clearHint();
                    ui.hot=id;
                    if(id){
                        TRACKMOUSEEVENT track{sizeof(track),TME_LEAVE|TME_HOVER,hwnd,400};
                        TrackMouseEvent(&track);
                        editor.invalidate();
                    }
                }
                if(id||ui.manage)return 0;
            }
            break;
        case WM_LBUTTONUP:case WM_CAPTURECHANGED:case WM_CANCELMODE:
            if(drag&&!replay){endDrag();return 0;}
            break;
        case WM_RBUTTONUP:
            if(!ui.manage&&!collapsed&&renderer.pictures.click(editor,{GET_X_LPARAM(l),GET_Y_LPARAM(l)},true))return 0;
            menu();return 0;
        case WM_NCRBUTTONUP:case WM_CONTEXTMENU:menu();return 0;
        case WM_KEYDOWN:
            if(w==VK_ESCAPE){
                if(ui.manage)drawer(false);
                else {ui.palette=false;editor.invalidate();}
                return 0;
            }
            break;
        case WM_ERASEBKGND:return 1;
        case WM_PAINT:{
            PAINTSTRUCT ps{};BeginPaint(hwnd,&ps);EndPaint(hwnd,&ps);
            if(!IsIconic(hwnd)&&!drag){
                if(ui.hover&&!ui.manage){
                    ui.format=editor.activeFormats();
                }
                renderer.paint(editor,pinned);
            }
            return 0;
        }
        case WM_DISPLAYCHANGE:renderer.whiteDue=0;break;
        case WM_DPICHANGED:{
            auto r=reinterpret_cast<RECT*>(l);
            SetWindowPos(hwnd,nullptr,r->left,r->top,r->right-r->left,r->bottom-r->top,SWP_NOZORDER);
            return 0;
        }
        case WM_WINDOWPOSCHANGED:
            if(Renderer::windows.size()>1)for(auto r:Renderer::windows)r->relayer();
            break;
        case WM_SIZE:resize();renderer.refresh(true);return 0;
        case WM_ENTERSIZEMOVE:moving=true;break;
        case WM_EXITSIZEMOVE:
            moving=false;renderer.refresh(true);
            if(!seconds)SetTimer(hwnd,0x7307,500,nullptr);
            break;
        case WM_MOVE:if(moving&&!drag)renderer.refresh(true);break;
        case LayoutChanged:
            renderer.layoutPosted=false;
            if(!moving&&!IsIconic(hwnd)){
                renderer.refresh(true);
                if(GetTickCount64()<renderer.motionPresentUntil)UpdateWindow(hwnd);
            }
            return 0;
        case FrameReady:
            if(!moving){
                bool moved=pinned&&renderer.peerMoved();
                renderer.refresh(moved);
                if(moved)UpdateWindow(hwnd);
            }
            else if(drag&&drag->shown&&!replay&&GetTickCount64()-drag->lastMove>=18)
                drag->frame(drag->last.left-drag->start.left,drag->last.top-drag->start.top,editor,pinned,true);
            return 0;
        case WM_TIMER:
            if(w==0x7307){KillTimer(hwnd,w);save();return 0;}
            if(w==0x7306){animate();return 0;}
            if(w==0x7305){
                double t=(GetTickCount64()-dragStart)/1000.;
                if(t>=4){KillTimer(hwnd,w);endDrag();}
                else if(drag){
                    // Keep an interior probe point throughout replay on low-DPI screens.
                    int amplitude=std::min(210,renderer.width/2-52);
                    drag->frame(300+int(amplitude*sin(t*2)),120+int(90*cos(t*3)),editor,pinned);
                }
                return 0;
            }
            if(w==0x7301){KillTimer(hwnd,w);if(editor.dirty)save();return 0;}
            if(w==0x7302){
                if(drag&&drag->shown&&!replay&&GetTickCount64()-drag->lastMove>=18&&GetTickCount64()>=renderer.dragLayoutDue)
                    drag->frame(drag->last.left-drag->start.left,drag->last.top-drag->start.top,editor,pinned,true);
                if(!moving&&!IsIconic(hwnd)){
                    POINT cursor{};GetCursorPos(&cursor);
                    hover(WindowFromPoint(cursor)==hwnd||GetForegroundWindow()==hwnd||ui.palette);
                    renderer.refresh(true);renderer.contrast(editor);
                }
                return 0;
            }
            if(w==0x7303){
                if(editor.visible&&GetFocus()==hwnd){editor.blink=!editor.blink;editor.invalidate();}
                return 0;
            }
            if(w==0x7304){
                ++elapsed;
                if(multiTest&&elapsed==2)requested=documents;
                if(replay&&elapsed==2){beginDrag();SetTimer(hwnd,0x7305,1,nullptr);}
                if(!callback(this,3,elapsed)) failure=E_FAIL;
                if(elapsed>=seconds)PostMessage(hwnd,WM_CLOSE,0,0);
                return 0;
            }
            break;
        case WM_SETFOCUS:if(collapsed)return 0;editor.service->OnTxUIActivate();break;
        case WM_KILLFOCUS:editor.send(msg,w,l);editor.service->OnTxUIDeactivate();return 0;
        case WM_APP+21:renderer.pictures.stale=true;return 0;
        case WM_LBUTTONDOWN:{
            POINT p{GET_X_LPARAM(l),GET_Y_LPARAM(l)};
            SetFocus(hwnd);
            if(int id=hit(p)){action(id);return 0;}
            if(ui.manage)return 0;
            if(ui.palette){ui.palette=false;editor.invalidate();}
            if(renderer.pictures.click(editor,p)||todoAt(p))return 0;
            break;
        }
        case WM_MOUSEWHEEL:
            if(ui.manage){
                ui.first=std::clamp(ui.first-GET_WHEEL_DELTA_WPARAM(w)/120,0,std::max(0,int(ui.matches.size())-ui.page()));
                editor.invalidate();return 0;
            }break;
        case WM_DROPFILES:{
            auto drop=HDROP(w);
            if(!ui.manage&&!collapsed){
                auto count=DragQueryFile(drop,0xffffffff,nullptr,0);
                for(UINT i=0;i<count;i++){
                    wchar_t file[32768]{};
                    if(DragQueryFile(drop,i,file,ARRAYSIZE(file)))picture(this,file);
                }
            }
            DragFinish(drop);return 0;
        }
        case WM_CHAR:
            if(ui.manage){
                if(w==13&&!ui.trash&&ui.first<int(ui.matches.size()))
                    action(Chrome::Open+ui.rows[ui.matches[ui.first]].index);
                else if(w==8||w>=32)searchText(wchar_t(w));
                return 0;
            }
            if(!collapsed&&!editor.composing){
                if(w==8){
                    DWORD a{},b{};editor.send(EM_GETSEL,WPARAM(&a),LPARAM(&b));
                    auto start=editor.send(EM_LINEINDEX,-1);
                    if(a==b&&start>=0&&a-start<=2&&callback(this,4,263))return 0;
                }
                if(w==L' '){
                    DWORD a{},b{};editor.send(EM_GETSEL,WPARAM(&a),LPARAM(&b));
                    auto start=editor.send(EM_LINEINDEX,-1);
                    if(a==b&&start>=0&&a>start&&a-start<=3&&callback(this,4,259))return 0;
                }
                if(w==13){
                    if(GetKeyState(VK_SHIFT)&0x8000)editor.send(EM_REPLACESEL,TRUE,LPARAM(L"\v"));
                    else callback(this,4,260);
                    return 0;
                }
            }
            break;
        case WM_IME_STARTCOMPOSITION:editor.composing=true;break;
        case WM_IME_ENDCOMPOSITION:editor.composing=false;break;
        case WM_CLOSE:
            if(!save()||!callback(this,7,index))return 0;
            closed=true;return 0;
        }
        if((collapsed||ui.manage)&&msg!=WM_SYSKEYDOWN&&msg!=WM_SYSCHAR){
            if(ui.manage&&msg==WM_IME_CHAR){SendMessage(hwnd,WM_CHAR,w,l);return 0;}
            return DefWindowProc(hwnd,msg,w,l);
        }
        if(msg==WM_SETFOCUS||msg==WM_TIMER||msg==WM_CAPTURECHANGED||
           (msg>=WM_KEYFIRST&&msg<=WM_KEYLAST)||(msg>=WM_MOUSEFIRST&&msg<=WM_MOUSELAST)||
           (msg>=WM_IME_STARTCOMPOSITION&&msg<=WM_IME_COMPOSITION)||(msg>=WM_IME_SETCONTEXT&&msg<=WM_IME_KEYUP)){
            LRESULT result=0;
            if(editor.service->TxSendMessage(msg,w,l,&result)==S_OK)return result;
        }
        return DefWindowProc(hwnd,msg,w,l);
    }
    static LRESULT CALLBACK dispatch(HWND window,UINT msg,WPARAM w,LPARAM l) noexcept{
        auto self=reinterpret_cast<Host*>(GetWindowLongPtr(window,GWLP_USERDATA));
        if(!self)return DefWindowProc(window,msg,w,l);
        try{return self->process(msg,w,l);}
        catch(...){self->failure=winrt::to_hresult();PostQuitMessage(1);return 0;}
    }
    void open(){
        WNDCLASS wc{};
        wc.hInstance=GetModuleHandle(nullptr);wc.lpfnWndProc=dispatch;
        wc.lpszClassName=L"GlassNote.Hybrid";wc.style=CS_DBLCLKS;
        if(!RegisterClass(&wc)&&GetLastError()!=ERROR_CLASS_ALREADY_EXISTS)winrt::throw_last_error();
        int dpi=GetDpiForSystem();
        int delta=int(Renderer::windows.size()%6)*115;
        int x=100+delta,y=120+delta/2,width=MulDiv(356,dpi,96),height=MulDiv(seconds?316:566,dpi,96);
        snapNew(x,y,width,height,dpi);
        hwnd=CreateWindowEx(WS_EX_NOREDIRECTIONBITMAP|WS_EX_TOOLWINDOW,wc.lpszClassName,L"GlassNote Hybrid",
            WS_POPUP|WS_THICKFRAME|WS_SYSMENU,x,y,width,height,
            nullptr,nullptr,wc.hInstance,nullptr);
        if(!hwnd)winrt::throw_last_error();
        SetWindowLongPtr(hwnd,GWLP_USERDATA,reinterpret_cast<LONG_PTR>(this));
        renderer.init(hwnd);
        renderer.adaptive=flags&4;
        ui.current=index;
        DragAcceptFiles(hwnd,TRUE);
        resize();
        editor.init(hwnd);
        editor.loading=true;
        int choice=callback(this,1,index);
        if(choice<1||choice>6)throw winrt::hresult_error(E_FAIL);
        restyle(choice-1);
        editor.loading=false;editor.dirty=false;
        ready=true;
        SetWindowPos(hwnd,nullptr,0,0,0,0,SWP_FRAMECHANGED|SWP_NOZORDER|SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE);
        if(restorePill)fold();
        ShowWindow(hwnd,seconds?SW_SHOWNOACTIVATE:SW_SHOW);
        renderer.refresh(true);
        SetTimer(hwnd,0x7302,100,nullptr);
        SetTimer(hwnd,0x7303,GetCaretBlinkTime(),nullptr);
        if(seconds&&index==0)SetTimer(hwnd,0x7304,1000,nullptr);
        for(auto r:Renderer::windows)r->relayer();
    }
    // Out-of-context WinEvents are delivered on the registering UI thread.
    // Coalesce notifications; never render or open a capture session in a callback.
    static constexpr UINT LayoutChanged=WM_APP+42;
    static void CALLBACK onLocation(HWINEVENTHOOK,DWORD,HWND peer,LONG object,LONG child,DWORD,DWORD) noexcept {
        if(!peer||object!=OBJID_WINDOW||child!=CHILDID_SELF||GetAncestor(peer,GA_ROOT)!=peer)return;
        RECT bounds{};
        bool visible=IsWindowVisible(peer)&&!IsIconic(peer)&&GetWindowRect(peer,&bounds);
        for(auto r:Renderer::windows){
            if(r->layoutPosted)continue;
            RECT area{},overlap{};
            if((visible&&GetWindowRect(r->hwnd,&area)&&IntersectRect(&overlap,&bounds,&area))||
               std::any_of(r->layout.begin(),r->layout.end(),[peer](auto& layer){return layer.window==peer;}))
                r->layoutPosted=PostMessage(r->hwnd,LayoutChanged,0,0)!=0;
        }
    }
    struct WatchMoves {
        HWINEVENTHOOK hook=SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE,EVENT_OBJECT_LOCATIONCHANGE,
            nullptr,onLocation,0,0,WINEVENT_OUTOFCONTEXT|WINEVENT_SKIPOWNPROCESS);
        ~WatchMoves(){if(hook)UnhookWinEvent(hook);}
    };
    static HRESULT run(Recipe* styles,int count,int duration,Callback notify){
        std::vector<std::unique_ptr<Host>> notes;
        WatchMoves watchMoves;
        Shell shell;
        if(!(flags&1))shell.start(notify);
        documents=count;requested=-1;
        auto latest=[&](){
            for(int n=0;n<documents;n++)if(notify(nullptr,8,n)>0)return n;
            return documents;
        };
        if(duration)requested=0;
        else if(!(flags&2)){
            for(int n=0;n<count;n++)if(notify(nullptr,8,n)==2)startupNotes.push_back(n);
            if(startupNotes.empty())requested=latest();
        }
        MSG m{};
        for(;;){
            if(quitting){
                bool saved=true;
                for(auto& h:notes)if(!h->closed&&!h->save())saved=false;
                if(saved)break;
                quitting=false;
            }
            if(shell.command){
                int command=std::exchange(shell.command,0);
                if(command==1)requested=documents;
                else if(command==2){
                    if(notes.empty()){requested=latest();manageRequested=true;}
                    else{
                        auto& active=*notes.back();
                        SetForegroundWindow(active.hwnd);active.drawer(!active.ui.manage);
                    }
                }else if(command==3){
                    if(notes.empty())requested=latest();
                    for(auto& h:notes){ShowWindow(h->hwnd,SW_SHOW);SetForegroundWindow(h->hwnd);}
                }else if(command==4)notify(nullptr,9,0);
                else if(command==5)notify(nullptr,10,0);
                else if(command==6){quitting=true;continue;}
            }
            if(removeIndex>=0){
                int id=std::exchange(removeIndex,-1);
                auto it=std::find_if(notes.begin(),notes.end(),[&](auto& h){return h->index==id;});
                if((it==notes.end()||(*it)->save())&&notify(nullptr,6,id)){
                    if(it!=notes.end())(*it)->closed=true;
                    for(auto& h:notes)if(!h->closed&&h->ui.manage)h->loadRows();
                }
            }
            for(auto& h:notes){
                if(FAILED(h->failure))return h->failure;
                if(duration&&h->closed)return S_OK;
            }
            std::erase_if(notes,[](auto& h){return h->closed;});
            if(requested<0&&!startupNotes.empty()){
                requested=startupNotes.front();startupNotes.pop_front();
            }
            if(requested>=0){
                int next=std::exchange(requested,-1);
                auto current=std::find_if(notes.begin(),notes.end(),[&](auto& h){return h->index==next;});
                if(current!=notes.end())SetForegroundWindow((*current)->hwnd);
                else if(notes.size()<MAXIMUM_WAIT_OBJECTS-1){
                    auto h=std::make_unique<Host>();
                    h->recipes=styles;h->seconds=abs(duration);h->replay=duration<0;h->callback=notify;h->index=next;
                    h->open();
                    if(manageRequested){h->drawer(true);manageRequested=false;}
                    notes.push_back(std::move(h));
                    documents=std::max(documents,next+1);
                }
            }
            if(!startupNotes.empty())continue;
            if(notes.empty()&&!shell.window)break;
            HANDLE signals[MAXIMUM_WAIT_OBJECTS]{};
            DWORD n=0;
            for(auto& h:notes)signals[n++]=h->renderer.complete.get();
            auto result=MsgWaitForMultipleObjectsEx(n,signals,INFINITE,QS_ALLINPUT,MWMO_INPUTAVAILABLE);
            if(result==WAIT_FAILED)winrt::throw_last_error();
            if(result<n){notes[result]->renderer.resolve();continue;}
            if(!PeekMessage(&m,nullptr,0,0,PM_REMOVE))continue;
            if(m.message==WM_QUIT)return m.wParam?E_FAIL:S_OK;
            if(m.message==WM_KEYDOWN&&(GetKeyState(VK_CONTROL)&0x8000)&&!(GetKeyState(VK_MENU)&0x8000)){
                auto current=std::find_if(notes.begin(),notes.end(),[&](auto& h){return h->hwnd==m.hwnd;});
                if(current!=notes.end()){
                    (*current)->clearHint();
                    if(m.wParam=='N'){if(!(m.lParam&(1<<30)))requested=documents;continue;}
                    if((*current)->ui.manage){(*current)->searchShortcut(m.wParam);continue;}
                    int key=int(m.wParam);
                    if(key=='X'&&(GetKeyState(VK_SHIFT)&0x8000))key=262;
                    if(key=='S'){(*current)->save();continue;}
                    if(!(*current)->collapsed&&notify(current->get(),4,key))continue;
                }
            }
            TranslateMessage(&m);DispatchMessage(&m);
        }
        return S_OK;
    }
    ~Host(){
        ready=false;
        drag.reset();renderer.resetSources();editor.close();
        if(hwnd)DestroyWindow(hwnd);
    }
};
extern "C" LRESULT gn_edit(Host* h,UINT msg,WPARAM w,LPARAM l) noexcept {
    if(msg==EM_SETCHARFORMAT||msg==EM_SETPARAFORMAT)h->renderer.pictures.stale=true;
    return h->editor.send(msg,w,l);
}
extern "C" void gn_position(Host* h,int* v,int restore) noexcept {
    if(restore){
        h->restorePill=v[5]!=0;
        h->pinned=v[4]!=0;
        int dpi=GetDpiForWindow(h->hwnd);
        if(v[6]){v[2]=MulDiv(v[2],dpi,96);v[3]=MulDiv(v[3],dpi,96);}
        if(v[2]<220||v[3]<150||v[2]>8192||v[3]>8192)return;
        if(abs((long long)v[0])>100000||abs((long long)v[1])>100000){v[0]=100;v[1]=120;}
        RECT top{v[0],v[1],v[0]+v[2],v[1]+30};
        if(!MonitorFromRect(&top,MONITOR_DEFAULTTONULL))return;
        h->pinned=v[4]!=0;
        SetWindowPos(h->hwnd,h->pinned?HWND_TOPMOST:HWND_NOTOPMOST,v[0],v[1],v[2],v[3],SWP_NOACTIVATE);
    }else{
        RECT r{};GetWindowRect(h->hwnd,&r);
        v[0]=r.left;v[1]=r.top;v[2]=h->collapsed?h->expandedWidth:r.right-r.left;
        v[3]=h->collapsed?h->expandedHeight:r.bottom-r.top;v[4]=h->pinned;v[5]=h->collapsed;
    }
}
extern "C" void gn_stats(Host* h,Stats* s) noexcept {
    auto& r=h->renderer;
    unsigned layers=0;
    for(auto window:Renderer::windows)layers+=window->layerDraws;
    *s={r.draws,r.updates,r.wgcFrames,h->dragFrames+(h->drag?h->drag->frames:0),
        unsigned(Renderer::windows.size()),layers,r.sessionStarts,r.captureErrors};
}
extern "C" void gn_row(Host* h,int index,int style,int deleted,const wchar_t* title,const wchar_t* detail,
                       const wchar_t* search,const wchar_t* time) noexcept {
    try{h->ui.rows.push_back({index,std::clamp(style,0,5),(deleted&1)!=0,(deleted&2)!=0,title,detail,search,time});}catch(...){}
}
extern "C" void gn_summary(Host* h,const wchar_t* title,int pending) noexcept {
    try{h->ui.title=title;h->ui.pending=pending;}catch(...){}
}
extern "C" int gn_picture(Host* h,const wchar_t* file,const wchar_t* path,const wchar_t* token,int restore) noexcept {
    try{
        h->renderer.pictures.import(h->editor,file,path,token,restore!=0);return 1;
    }catch(...){return 0;}
}
extern "C" int gn_run(Recipe* recipes,int count,int seconds,int flags,Callback callback,int(*picture)(void*,const wchar_t*)) noexcept {
    if(!recipes||!callback||count<0)return E_INVALIDARG;
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    auto init=OleInitialize(nullptr);
    if(FAILED(init))return init;
    HRESULT result=S_OK;
    try{
        Host::multiTest=count==0&&seconds!=0;
        Host::flags=flags;Host::picture=picture;
        result=Host::run(recipes,seconds?std::max(1,count):count,seconds,callback);
    }catch(...){result=winrt::to_hresult();}
    OleUninitialize();
    return result;
}
