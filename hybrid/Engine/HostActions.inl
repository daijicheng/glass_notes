// Members of Host. Keep drawing and pointer geometry together in Chrome.
Chrome& ui=renderer.ui;
int expandedWidth{};
bool restorePill{};
static inline int flags{};
static inline int removeIndex=-1;
static inline bool quitting{};
static inline bool manageRequested{};
static inline int (*picture)(void*,const wchar_t*){};
static inline std::deque<int> startupNotes;

bool save(){
    if(callback(this,2,style)){editor.dirty=false;return true;}
    if(!seconds)MessageBox(hwnd,L"保存失败。已保留打开的便签，请检查数据目录。",L"GlassNote",MB_ICONERROR);
    return false;
}
void clearHint(){
    if(!ui.hot&&!ui.hintVisible)return;
    TRACKMOUSEEVENT cancel{sizeof(cancel),TME_CANCEL|TME_HOVER,hwnd,0};
    TrackMouseEvent(&cancel);
    ui.hot=0;
    ui.hintVisible=false;
    editor.invalidate();
}
void hover(bool on){
    if(moving||collapsed||ui.manage||ui.hover==on)return;
    ui.hover=on;
    if(!on){ui.palette=false;clearHint();renderer.pictures.hovered=-1;}
    SetTimer(hwnd,0x7306,15,nullptr);
}
void animate(){
    ui.fade=std::clamp(ui.fade+(ui.hover?.1f:-.1f),0.f,1.f);
    if(ui.fade==0||ui.fade==1)KillTimer(hwnd,0x7306);
    editor.resize(renderer.width,renderer.height,renderer.scene.dpi,ui.fade);
    editor.invalidate();
}
void loadRows(){
    ui.rows.clear();callback(this,5,index);ui.filter();
    ui.startup=callback(this,11,0)!=0;
    editor.invalidate();
}
void drawer(bool show){
    if(show==ui.manage)return;
    clearHint();
    if(collapsed)fold();
    if(show&&!save())return;
    ui.manage=show;
    ui.palette=ui.trash=ui.selectQuery=false;ui.query.clear();
    if(show){
        editor.send(WM_KILLFOCUS);
        loadRows();
    }else if(GetFocus()==hwnd)editor.send(WM_SETFOCUS);
    editor.invalidate();
}
void searchText(wchar_t ch){
    if(ui.selectQuery){ui.query.clear();ui.selectQuery=false;}
    else if(ch==8&&!ui.query.empty()){
        bool pair=IS_LOW_SURROGATE(ui.query.back())&&ui.query.size()>1&&IS_HIGH_SURROGATE(ui.query[ui.query.size()-2]);
        ui.query.resize(ui.query.size()-(pair?2:1));
    }
    if(ch>=32&&ui.query.size()<256)ui.query+=ch;
    ui.filter();editor.invalidate();
}
void searchShortcut(WPARAM key){
    if(key=='A'){ui.selectQuery=true;editor.invalidate();}
    if(key!='V'||!OpenClipboard(hwnd))return;
    auto data=GetClipboardData(CF_UNICODETEXT);
    if(data){
        auto text=static_cast<const wchar_t*>(GlobalLock(data));
        if(text){
            if(ui.selectQuery)ui.query.clear();
            ui.selectQuery=false;
            auto count=GlobalSize(data)/sizeof(wchar_t);
            for(size_t i=0;i<count&&text[i]>=32&&ui.query.size()<256;i++)ui.query+=text[i];
            GlobalUnlock(data);
        }
    }
    CloseClipboard();ui.filter();editor.invalidate();
}
void togglePin(){
    pinned=!pinned;
    SetWindowPos(hwnd,pinned?HWND_TOPMOST:HWND_NOTOPMOST,0,0,0,0,SWP_NOSIZE|SWP_NOMOVE);
    editor.invalidate();
    save();
}
void pickImage(){
    wchar_t path[32768]{};
    OPENFILENAMEW ofn{};
    ofn.lStructSize=sizeof(ofn);ofn.hwndOwner=hwnd;
    ofn.lpstrFilter=L"图片\0*.png;*.jpeg;*.jpg;*.bmp;*.gif;*.tif;*.tiff;*.webp\0";
    ofn.lpstrFile=path;ofn.nMaxFile=ARRAYSIZE(path);
    ofn.Flags=OFN_FILEMUSTEXIST|OFN_NOCHANGEDIR|OFN_PATHMUSTEXIST;
    if(GetOpenFileName(&ofn)&&!picture(this,path))MessageBox(hwnd,L"无法读取图片。",L"GlassNote",MB_ICONWARNING);
}
int hit(POINT p){
    return ui.hit(p.x/ui.scale-8,p.y/ui.scale-8);
}
void action(int id){
    if(id>=Chrome::Remove){
        int n=id-Chrome::Remove;
        if(!ui.trash&&MessageBox(hwnd,L"将这张便签移入回收站？",L"GlassNote",MB_YESNO|MB_ICONQUESTION)!=IDYES)return;
        removeIndex=n;
    }else if(id>=Chrome::Open){
        if(!ui.trash){drawer(false);requested=id-Chrome::Open;}
    }else if(id>=Chrome::Swatch){
        ui.palette=false;restyle(id-Chrome::Swatch);save();
    }else if(id>=Chrome::Format){
        constexpr int keys[]={'B','I','U',262,'T',256,257,258};
        if(id-Chrome::Format==8)pickImage();
        else callback(this,4,keys[id-Chrome::Format]);
    }else switch(id){
        case Chrome::New:drawer(false);requested=documents;break;
        case Chrome::Manage:drawer(true);break;
        case Chrome::Pin:togglePin();break;
        case Chrome::Palette:ui.palette=!ui.palette;break;
        case Chrome::Fold:fold();save();break;
        case Chrome::Hide:PostMessage(hwnd,WM_CLOSE,0,0);break;
        case Chrome::Back:drawer(false);break;
        case Chrome::Trash:ui.trash=!ui.trash;ui.filter();break;
        case Chrome::Data:callback(this,10,0);break;
        case Chrome::Startup:
            callback(this,9,0);
            ui.startup=callback(this,11,0)!=0;
            break;
        case Chrome::Exit:quitting=true;break;
    }
    editor.invalidate();
}
bool todoAt(POINT p){
    if(p.x<editor.bounds.left||p.x>editor.bounds.left+int(20*ui.scale)||p.y<editor.bounds.top||p.y>=editor.bounds.bottom)return false;
    POINTL pt{p.x,p.y};
    auto pos=editor.send(EM_CHARFROMPOS,0,LPARAM(&pt));
    if(pos<0)return false;
    auto line=editor.send(EM_EXLINEFROMCHAR,0,pos);
    auto start=editor.send(EM_LINEINDEX,line);
    if(start<0)return false;
    POINTL first{};editor.send(EM_POSFROMCHAR,WPARAM(&first),start+1);
    if(p.y<first.y||p.y>first.y+22*ui.scale)return false;
    wchar_t prefix[3]{};
    TEXTRANGEW text{{LONG(start),LONG(start+2)},prefix};
    editor.send(EM_GETTEXTRANGE,0,LPARAM(&text));
    if((prefix[0]!=L'☐'&&prefix[0]!=L'☑')||prefix[1]!=L' ')return false;
    editor.send(EM_SETSEL,start,start);
    callback(this,4,261);return true;
}
void snapNew(int& x,int& y,int w,int h,int dpi){
    if(Renderer::windows.empty()||seconds)return;
    RECT origin{};GetWindowRect(Renderer::windows.back()->hwnd,&origin);
    MONITORINFO info{sizeof(info)};
    if(!GetMonitorInfo(MonitorFromRect(&origin,MONITOR_DEFAULTTONEAREST),&info))return;
    auto work=info.rcWork;
    int gap=MulDiv(8,dpi,96);
    std::vector<int> xs{origin.left,work.left,work.right-w},ys{origin.top,work.top,work.bottom-h};
    std::vector<RECT> used;
    for(auto item:Renderer::windows){
        RECT r{};GetWindowRect(item->hwnd,&r);used.push_back(r);
        xs.push_back(r.right+gap);xs.push_back(r.left-w-gap);
        ys.push_back(r.bottom+gap);ys.push_back(r.top-h-gap);
    }
    int distance=INT_MAX;
    for(int a:xs)for(int b:ys){
        RECT rc{a,b,a+w,b+h},hit{};
        if(a<work.left||b<work.top||rc.right>work.right||rc.bottom>work.bottom)continue;
        if(std::any_of(used.begin(),used.end(),[&](const RECT& u){return IntersectRect(&hit,&rc,&u);}))continue;
        int d=abs(a-origin.left)+abs(b-origin.top);
        if(d<distance){x=a;y=b;distance=d;}
    }
}
