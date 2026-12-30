#pragma once
#include <dwrite.h>
#include <map>
#include <string>

// All hit boxes are in the same DIPs as the original inner panel.
struct Chrome {
    enum Action { None, New, Manage, Pin, Palette, Fold, Hide, Back, Startup, Data, Exit,
        Trash, Search, Format=20, Swatch=40, Open=1000, Remove=2000000 };
    struct Row {
        int index,style;
        bool deleted,pinned;
        std::wstring title,detail,search,time;
    };
    std::vector<Row> rows;
    std::vector<size_t> matches;
    static constexpr unsigned colors[]={0xcbd5e1,0x3b82f6,0xfcd34d,0xf8fafc,0x1e293b,0x67e8f9};
    static constexpr int order[]={5,0,1,2,3,4};
    float width{},height{},scale=1,fade{};
    bool hover{},palette{},manage{},trash{},startup{},collapsed{},light{},pinned{};
    int hot{},style{},first{},current{},pending{};
    std::wstring title,query;
    bool selectQuery{};
    static constexpr float barWidth=268,barHeight=38,barBottom=33;
    unsigned format{};
    com_ptr<IDWriteFactory> factory;
    std::map<int,com_ptr<IDWriteTextFormat>> fonts;
    ID2D1RenderTarget* rt{};
    ID2D1SolidColorBrush* brush{};
    void init(){
        check_hresult(DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED,__uuidof(IDWriteFactory),
             reinterpret_cast<IUnknown**>(factory.put())));
    }
    void size(int w,int h,float dpi){
        width=w/dpi-16;height=h/dpi-16;scale=dpi;
    }
    void filter(){
        first=0;matches.clear();
        std::stable_sort(rows.begin(),rows.end(),[](auto& a,auto& b){return a.time>b.time;});
        for(size_t i=0;i<rows.size();++i){
            auto& row=rows[i];
            if(row.deleted!=trash)continue;
            if(!query.empty()&&FindNLSStringEx(LOCALE_NAME_USER_DEFAULT,FIND_FROMSTART|NORM_IGNORECASE,
                row.search.c_str(),-1,query.c_str(),-1,nullptr,nullptr,nullptr,0)<0)continue;
            matches.push_back(i);
        }
    }
    int page()const{return std::max(1,int((height-144)/68));}
    int hit(float x,float y)const{
        if(collapsed)return x>=width-44?Fold:None;
        if(manage){
            if(y<47)return x<50?Back:x>width-52?New:None;
            if(y<92)return x>width-52?Trash:Search;
            if(y>height-48)return x>width-62?Exit:x>width-139?Data:Startup;
            int line=int((y-94)/68),i=first+line;
            if(y>=94&&line<page()&&i<int(matches.size()))
                return (x>width-74?Remove:Open)+rows[matches[i]].index;
            return None;
        }
        if(y>=8&&y<=38){
            if(x>=14&&x<=40)return New;
            if(x>=46&&x<=72)return Manage;
            for(int i=0;i<4;i++)if(fabsf(x-(width-27-32*i))<=14)return Hide-i;
        }
        if(palette&&fabsf(y-(height-83))<21)
            for(int i=0;i<6;i++)if(fabsf(x-(width*.5f+(i-2.5f)*35))<16)return Swatch+order[i];
        if(fabsf(y-(height-barBottom))<barHeight*.5f)
            for(int i=0;i<9;i++)if(fabsf(x-buttonX(i))<=13)return Format+i;
        return None;
    }
    float buttonX(int i)const{return width*.5f+(i-4)*27+(i<4?-4:4);}
    bool hintVisible{};
    POINT hintPoint{};
    const wchar_t* hint(int id)const{
        static constexpr const wchar_t* formats[]={
            L"加粗  Ctrl+B",L"斜体  Ctrl+I",L"下划线  Ctrl+U",L"删除线  Ctrl+Shift+X",
            L"待办事项  Ctrl+T",L"项目符号列表",L"标题",L"代码块",L"插入图片"};
        static constexpr const wchar_t* materials[]={
            L"清透 · Clear",L"标准 · Regular",L"琥珀 · Amber",
            L"磨砂 · Frosted",L"深色 · Dark",L"透镜 · Lens"};
        if(id>=Format&&id<Format+9)return formats[id-Format];
        if(id>=Swatch&&id<Swatch+6)return materials[id-Swatch];
        if(id>=Remove)return trash?L"恢复便签":L"移入回收站";
        if(id>=Open)return trash?nullptr:L"打开便签";
        switch(id){
        case New:return L"新建便签  Ctrl+N";
        case Manage:return L"管理便签";
        case Pin:return pinned?L"取消置顶":L"置顶便签";
        case Palette:return palette?L"收起材质选项":L"切换玻璃材质";
        case Fold:return collapsed?L"展开便签":L"折叠便签";
        case Hide:return L"保存并关闭";
        case Back:return L"返回便签";
        case Startup:return startup?L"关闭开机自启":L"开启开机自启";
        case Data:return L"打开数据目录";
        case Exit:return L"退出 GlassNote";
        case Trash:return trash?L"返回便签列表":L"查看回收站";
        case Search:return L"搜索标题或正文";
        default:return nullptr;
        }
    }
    void drawHint(){
        auto text=hint(hot);
        if(!text)return;
        float w=20;
        for(auto p=text;*p;++p)w+=*p<128?7.f:12.f;
        float x=hintPoint.x/scale-8,y=hintPoint.y/scale-8;
        x=std::clamp(x-w/2,12.f,std::max(12.f,width-w-12));
        y=collapsed?10.f:y<height/2?y+22:y-48;
        box(x,y,w,26,7,0x111827,.96f);
        label(text,x,y,w,26,12,0xffffff,true);
    }
    void color(unsigned rgb,float a=1){
        brush->SetColor(D2D1::ColorF(rgb,a));
    }
    void box(float x,float y,float w,float h,float r,unsigned rgb,float alpha){
        color(rgb,alpha);
        rt->FillRoundedRectangle(D2D1::RoundedRect(D2D1::RectF(x,y,x+w,y+h),r,r),brush);
    }
    void line(float x,float y,float u,float v,float stroke=1.45f){
        rt->DrawLine({x,y},{u,v},brush,stroke);
    }
    void symbol(wchar_t id,float x,float y,unsigned rgb){
        color(rgb);
        auto l=[&](float a,float b,float c,float d){line(x+a,y+b,x+c,y+d,1.25f);};
        auto rect=[&](float a,float b,float c,float d){rt->DrawRectangle({x+a,y+b,x+c,y+d},brush,1.2f);};
        switch(id){
        case 0xe710:l(0,-5,0,5);l(-5,0,5,0);break;
        case 0xe711:l(-4,-4,4,4);l(-4,4,4,-4);break;
        case 0xe72b:l(2,-5,-3,0);l(-3,0,2,5);break;
        case 0xe70d:l(-5,-2,0,3);l(0,3,5,-2);break;
        case 0xe70e:l(-5,2,0,-3);l(0,-3,5,2);break;
        case 0xe8fd:
            for(int n=-4;n<=4;n+=4){l(-5.f,float(n),-3.5f,float(n));l(-2.f,float(n),5.f,float(n));}
            break;
        case 0xe718:l(0,2,0,6);l(-4,-5,4,-5);l(-2,-5,-2,0);l(2,-5,2,0);
            l(-2,0,-4,2);l(2,0,4,2);l(-4,2,4,2);break;
        case 0xe70b:rect(-4,-5,4,5);l(-2,-2,2,-2);l(-2,1,2,1);break;
        case 0xe721:rt->DrawEllipse({{x-1,y-1},4,4},brush,1.25f);l(2,2,5,5);break;
        case 0xe74d:l(-6,-3,6,-3);l(-2,-5,2,-5);rect(-4,-3,4,5);l(-1,0,-1,3);l(1,0,1,3);break;
        case 0xe73a:rect(-5,-5,5,5);l(-3,0,-1,2);l(-1,2,3,-2);break;
        case 0xeb9f:rect(-6,-5,6,5);l(-6,3,-2,-1);l(-2,-1,1,2);l(1,2,3,0);l(3,0,6,3);
            rt->FillEllipse({{x+2,y-2},1,1},brush);break;
        }
    }
    void label(const std::wstring& s,float x,float y,float w,float h,float size,unsigned rgb,
               bool center=false,bool bold=false,bool icons=false,bool italic=false){
        if(icons){if(!s.empty())symbol(s[0],x+w/2,y+h/2,rgb);return;}
        int key=int(size*10)*16+center+2*bold+4*icons+8*italic;
        auto& font=fonts[key];
        if(!font){
            check_hresult(factory->CreateTextFormat(icons?L"Segoe Fluent Icons":L"Microsoft YaHei UI",nullptr,
                bold?DWRITE_FONT_WEIGHT_BOLD:DWRITE_FONT_WEIGHT_NORMAL,italic?DWRITE_FONT_STYLE_ITALIC:DWRITE_FONT_STYLE_NORMAL,
                DWRITE_FONT_STRETCH_NORMAL,size,L"zh-CN",font.put()));
            font->SetTextAlignment(center?DWRITE_TEXT_ALIGNMENT_CENTER:DWRITE_TEXT_ALIGNMENT_LEADING);
            font->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
            font->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
        }
        color(rgb);
        rt->DrawText(s.data(),UINT(s.size()),font.get(),{x,y,x+w,y+h},brush,D2D1_DRAW_TEXT_OPTIONS_CLIP);
    }
    void icon(int action,float x,float y,const wchar_t* glyph,bool active=false){
        auto fg=light?0xf8fafc:0x0f172a;
        box(x-13,y-13,26,26,13,active?0x168aff:0xffffff,active?1:hot==action?.32f:light?.115f:.17f);
        color(0xffffff,light?.16f:.27f);
        rt->DrawEllipse({{x,y},12.6f,12.6f},brush,.8f);
        label(glyph,x-13,y-13,26,26,12,active?0xffffff:fg,true,false,true);
    }
    void drawer(){
        auto fg=light?0xf8fafc:0x0f172a;
        auto secondary=light?0xcbd5e1:0x475569;
        box(0,0,width,height,28,light?0x0e121a:0xffffff,.36f);
        icon(Back,30,28,L"\ue72b");icon(New,width-30,28,L"\ue710");
        box(51,24,8,8,4,0x38bdf8,1);
        label(L"GlassNote",65,13,109,30,15,fg,false,true);
        label(L"v3.5.1",160,14,70,28,10,secondary);
        box(16,52,width-70,34,12,fg,.10f);
        label(L"\ue721",21,52,26,34,13,secondary,true,false,true);
        if(selectQuery&&!query.empty())box(48,58,width-110,22,4,0x168aff,.4f);
        label(query.empty()?L"搜索便签标题或正文…":query,49,52,width-110,34,12,query.empty()?secondary:fg);
        icon(Trash,width-31,69,L"\ue74d",trash);
        if(matches.empty())label(trash?L"回收站为空":L"没有匹配的便签",16,99,width-32,50,13,secondary,true);
        for(int n=0;n<page()&&first+n<int(matches.size());++n){
            auto& row=rows[matches[first+n]];
            float y=94.f+n*68;
            box(16,y,width-32,61,15,fg,hot==Open+row.index?.18f:.09f);
            box(27,y+15,8,8,4,colors[row.style],1);
            bool badge=row.index==current||row.pinned;
            label(row.title,43,y+5,width-(badge?182:138),25,13,fg,false,true);
            if(badge){
                box(width-134,y+8,35,17,5,0x38bdf8,.2f);
                label(row.index==current?L"当前":L"置顶",width-134,y+8,35,17,9.5f,light?0xbae6fd:0x0369a1,true);
            }
            label(row.detail,43,y+29,width-116,23,11.2f,secondary);
            label(row.time.size()>=16?row.time.substr(5,11):L"",width-93,y+5,72,19,9.5f,secondary,true);
            box(width-66,y+30,39,22,7,trash?0x168aff:0xef4444,hot==Remove+row.index?.3f:.13f);
            label(trash?L"恢复":L"删除",width-66,y+30,39,22,10.2f,trash?0x168aff:light?0xfca5a5:0xdc2626,true);
        }
        box(16,height-47,width-32,1,0,fg,.16f);
        label(startup?L"☑ 开机自动启动":L"☐ 开机自动启动",19,height-44,130,38,11,fg);
        label(L"数据目录",width-139,height-44,72,38,11,fg,true);
        label(L"退出",width-62,height-44,46,38,11,fg,true);
    }
    void draw(ID2D1RenderTarget* target,ID2D1SolidColorBrush* ink,bool top){
        pinned=top;rt=target;brush=ink;
        rt->SetTransform(D2D1::Matrix3x2F::Scale(scale,scale)*D2D1::Matrix3x2F::Translation(8*scale,8*scale));
        auto fg=light?0xf8fafc:0x0f172a;
        if(collapsed){
            label(pinned?L"\ue718":L"\ue70b",12,0,24,46,13,fg,true,false,true);
            label(title.empty()?L"新建便签":title,42,0,width-(pending?150:88),46,13,fg,false,true);
            if(pending){
                box(width-104,12,59,22,11,0x168aff,.9f);
                label(std::to_wstring(pending)+L" 待办",width-104,12,59,22,11,0xffffff,true);
            }
            icon(Fold,width-23,23,L"\ue70e");
        }else if(manage)drawer();
        else{
            if(width>=332||fade==0)box(width*.5f-16,8+13.25f*fade,32,3.5f,1.75f,fg,.28f+.08f*fade);
            if(fade>0){
                ink->SetOpacity(fade);
                icon(New,27,23,L"\ue710");icon(Manage,59,23,L"\ue8fd");
                icon(Pin,width-123,23,L"\ue718",pinned);
                icon(Palette,width-91,23,L"");
                box(width-96.5f,17.5f,11,11,5.5f,colors[style],1);
                icon(Fold,width-59,23,L"\ue70d");icon(Hide,width-27,23,L"\ue711");
                float y=height-barBottom;
                const wchar_t* labels[]={L"B",L"I",L"U",L"S",L"\ue73a",L"\ue8fd",L"H",L"</>",L"\ueb9f"};
                for(int i=0;i<9;i++){
                    float x=buttonX(i);
                    bool active=i<8&&(format&(1<<i));
                    if(active||hot==Format+i)box(x-12.5f,y-12.5f,25,25,12.5f,active?0x168aff:fg,active?1:.13f);
                    label(labels[i],x-13,y-13,26,26,i==7?10:12.5f,active?0xffffff:fg,true,i==0||i==6,i==4||i==5||i==8,i==1);
                    if(i==2||i==3)line(x-4,y+(i==2?7.f:1.f),x+4,y+(i==2?7.f:1.f),1);
                }
                box(width*.5f-14,y-7,1,14,0,fg,.2f);
                if(palette){
                    y=height-83;
                    box(width*.5f-123,y-21,246,42,21,light?0x192434:0xffffff,.84f);
                    for(int i=0;i<6;i++){
                        float x=width*.5f+(i-2.5f)*35;
                        if(order[i]==style||hot==Swatch+order[i])box(x-14,y-14,28,28,14,fg,.8f);
                        box(x-12,y-12,24,24,12,colors[order[i]],1);
                    }
                }
                ink->SetOpacity(1);
            }
        }
        if(hintVisible)drawHint();
        rt->SetTransform(D2D1::Matrix3x2F::Identity());
    }
};
