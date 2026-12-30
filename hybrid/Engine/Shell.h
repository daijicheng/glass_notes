#pragma once
#include <deque>

using Callback=int(*)(void*,int,int);
struct Shell {
    HWND window{};
    NOTIFYICONDATAW tray{};
    HICON ownedIcon{};
    int iconSize{};
    bool refreshIcon(){
        UINT dpi=GetDpiForWindow(FindWindowW(L"Shell_TrayWnd",nullptr));
        int size=GetSystemMetricsForDpi(SM_CXSMICON,dpi?dpi:GetDpiForSystem());
        if(ownedIcon && size==iconSize)return false;
        auto icon=static_cast<HICON>(LoadImageW(GetModuleHandleW(nullptr),MAKEINTRESOURCEW(32512),
                                              IMAGE_ICON,size,size,LR_DEFAULTCOLOR));
        if(!icon){
            if(!tray.hIcon)tray.hIcon=LoadIcon(nullptr,IDI_APPLICATION);
            return false;
        }
        if(ownedIcon)DestroyIcon(ownedIcon);
        tray.hIcon=ownedIcon=icon;
        iconSize=size;
        return true;
    }
    Callback notify{};
    static constexpr UINT eventId=WM_APP+70;
    static constexpr UINT summonId=WM_APP+71;
    int command{};
    UINT taskbar=RegisterWindowMessage(L"TaskbarCreated");
    static LRESULT CALLBACK dispatch(HWND h,UINT m,WPARAM w,LPARAM l){
        auto self=reinterpret_cast<Shell*>(GetWindowLongPtr(h,GWLP_USERDATA));
        if(!self)return DefWindowProc(h,m,w,l);
        if(self->tray.cbSize && m==self->taskbar){
            self->refreshIcon();
            Shell_NotifyIcon(NIM_ADD,&self->tray);
            return 0;
        }
        if(self->tray.cbSize && (m==WM_DPICHANGED || m==WM_DISPLAYCHANGE || m==WM_SETTINGCHANGE)
            && self->refreshIcon())Shell_NotifyIcon(NIM_MODIFY,&self->tray);
        if(m==summonId||m==WM_HOTKEY){self->command=m==summonId?3:int(w);return 0;}
        if(m==eventId){
            if(l==WM_LBUTTONUP)self->command=2;
            if(l==WM_RBUTTONUP){
                auto menu=CreatePopupMenu();
                AppendMenu(menu,MF_STRING,1,L"新建液态玻璃便签   Alt+Shift+N");
                AppendMenu(menu,MF_STRING,2,L"管理所有便签 / 搜索");
                AppendMenu(menu,MF_STRING,3,L"唤出全部桌面便签   Alt+N");
                AppendMenu(menu,MF_SEPARATOR,0,nullptr);
                AppendMenu(menu,MF_STRING|(self->notify(nullptr,11,0)?MF_CHECKED:0),4,L"开机自动启动");
                AppendMenu(menu,MF_STRING,5,L"打开便签数据目录");
                AppendMenu(menu,MF_SEPARATOR,0,nullptr);
                AppendMenu(menu,MF_STRING,6,L"退出 GlassNote");
                POINT p{};GetCursorPos(&p);SetForegroundWindow(h);
                self->command=TrackPopupMenu(menu,TPM_RETURNCMD|TPM_RIGHTBUTTON,p.x,p.y,0,h,nullptr);
                DestroyMenu(menu);
                PostMessage(h,WM_NULL,0,0);
            }
            return 0;
        }
        if(m==WM_CLOSE||m==WM_ENDSESSION){if(m==WM_CLOSE||w)self->command=6;return 0;}
        return DefWindowProc(h,m,w,l);
    }
    void start(Callback cb){
        notify=cb;
        WNDCLASS wc{};wc.hInstance=GetModuleHandle(nullptr);wc.lpfnWndProc=dispatch;
        wc.lpszClassName=L"GlassNote.Hybrid.V3.Shell";
        if(!RegisterClass(&wc))winrt::throw_last_error();
        window=CreateWindowEx(WS_EX_TOOLWINDOW,wc.lpszClassName,L"",WS_POPUP,0,0,0,0,nullptr,nullptr,wc.hInstance,nullptr);
        if(!window)winrt::throw_last_error();
        SetWindowLongPtr(window,GWLP_USERDATA,LONG_PTR(this));
        tray.cbSize=sizeof(tray);tray.hWnd=window;tray.uID=1;
        tray.uFlags=NIF_MESSAGE|NIF_ICON|NIF_TIP;tray.uCallbackMessage=eventId;
        refreshIcon();
        wcscpy_s(tray.szTip,L"GlassNote · 液态玻璃便签");
        if(!Shell_NotifyIcon(NIM_ADD,&tray))winrt::throw_last_error();
        bool added=RegisterHotKey(window,1,MOD_ALT|MOD_SHIFT|MOD_NOREPEAT,'N')!=0;
        if(!RegisterHotKey(window,3,MOD_ALT|MOD_NOREPEAT,'N')||!added){
            tray.uFlags|=NIF_INFO;
            wcscpy_s(tray.szInfoTitle,L"GlassNote");
            wcscpy_s(tray.szInfo,L"部分快捷键已被占用，可从托盘打开便签。");
            Shell_NotifyIcon(NIM_MODIFY,&tray);
            tray.uFlags&=~NIF_INFO;
        }
    }
    ~Shell(){
        if(window){
            UnregisterHotKey(window,1);UnregisterHotKey(window,3);
            Shell_NotifyIcon(NIM_DELETE,&tray);
            DestroyWindow(window);
        }
        if(ownedIcon)DestroyIcon(ownedIcon);
    }
};
