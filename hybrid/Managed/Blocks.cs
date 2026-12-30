internal static unsafe partial class Program
{
    private const int SetSelection=0xb1, GetSelection=0xb0, Replace=0xc2;
    private const int GetFormat=0x43a, SetFormat=0x444;
    private static string Text(nint h)
    {
        int n=Math.Clamp((int)gn_edit(h,0x0e),0,2_000_000);
        var s=new char[n+1];
        fixed(char* p=s)gn_edit(h,0xd,n+1,(nint)p);
        return new string(s,0,Array.IndexOf(s,'\0')).Replace("\r\n","\r").Replace('\n','\r');
    }
    private static (int start,int end) Selection(nint h)
    {
        int a=0,b=0;
        gn_edit(h,GetSelection,(nint)(&a),(nint)(&b));
        return (a,b);
    }
    private static void Select(nint h,int start,int end)=>gn_edit(h,SetSelection,start,end);
    private static void Insert(nint h,string value)
    {
        fixed(char* p=value)gn_edit(h,Replace,1,(nint)p);
    }
    private static void FormatBlock(nint h,string kind,int effects=0)
    {
        int* fmt=stackalloc int[29];
        new Span<int>(fmt,29).Clear();
        fmt[0]=116;
        fmt[1]=unchecked((int)0xe400010f); // size, color, face, background, hidden, B/I/U/S
        fmt[2]=effects|0x44000000|(kind=="Heading"?1:0);
        fmt[3]=kind switch{"Heading"=>248,"Code"=>188,_=>207};
        var family=kind=="Code"?"Cascadia Mono":"Microsoft YaHei UI";
        family.AsSpan().CopyTo(new Span<char>((byte*)fmt+26,32));
        gn_edit(h,SetFormat,1,(nint)fmt);
    }
    private static void ListIndent(nint h,int start,bool enabled,bool code=false)
    {
        Select(h,start,start+(enabled?1:0));
        int* para=stackalloc int[39];
        new Span<int>(para,39).Clear();
        para[0]=156;para[1]=3;para[3]=enabled?315:code?150:0;para[4]=code?150:0;
        gn_edit(h,0x447,0,(nint)para); // EM_SETPARAFORMAT, PFM_STARTINDENT
        if(!enabled)return;
        int* fmt=stackalloc int[29];
        new Span<int>(fmt,29).Clear();
        fmt[0]=116;fmt[1]=fmt[2]=0x100; // CFM_HIDDEN, painted by Direct2D
        gn_edit(h,SetFormat,1,(nint)fmt);
    }
    private static int FontHeight(nint h)
    {
        int* fmt=stackalloc int[29];
        new Span<int>(fmt,29).Clear();
        fmt[0]=116;
        gn_edit(h,GetFormat,1,(nint)fmt);
        return fmt[3];
    }
    // RTF rounds font sizes to half-points. Accept both the live and persisted values.
    private static bool IsCode(int height)=>height is >=185 and <=191;
    private static bool Paragraph(nint h,string action)
    {
        var (a,b)=Selection(h);
        string text=Text(h);
        if(a<0||b>text.Length)return false;
        int left=a==0?0:text.LastIndexOf('\r',a-1)+1;
        int right=text.IndexOf('\r',b);
        if(right<0)right=text.Length;
        var line=text[left..right];
        bool todo=line.StartsWith("☐ ")||line.StartsWith("☑ ");
        bool bullet=line.StartsWith("• ");
        int old=todo||bullet?2:0;
        int height=FontHeight(h);
        bool special=height>=245||IsCode(height);
        if(action=="Back"){
            if(a!=b||a>left+old)return false;
            if(old!=0||special){
                Select(h,left,left+old);
                if(old!=0)Insert(h,"");
                ListIndent(h,left,false);
                Select(h,left,right-old);
                FormatBlock(h,"Paragraph");
                Select(h,left,left);
                return true;
            }
            if(left>=11&&text[left-2]=='\ue010'&&text[left-11]=='\ue010'){
                if(line.Length==0)Select(h,left-1,left);
                else Select(h,left-11,left);
                Insert(h,"");
                return true;
            }
            if(left==0)return false;
            Select(h,left-1,left);
            Insert(h,"");
            return true;
        }
        if(action=="Enter"){
            if(line.Length==old&&(old>0||special)){
                Select(h,left,right);Insert(h,"");
                ListIndent(h,left,false);FormatBlock(h,"Paragraph");
                return true;
            }
            if(a<left+old){a=left+old;b=Math.Max(a,b);Select(h,a,b);}
            string prefix=bullet?"• ":todo?"☐ ":"";
            Insert(h,"\r"+prefix);
            int start=a+1+prefix.Length;
            ListIndent(h,a+1,prefix.Length!=0);
            Select(h,start,start+right-b);
            FormatBlock(h,"Paragraph");
            Select(h,start,start);
            gn_edit(h,0xb7); // EM_SCROLLCARET
            return true;
        }
        if(action=="Check"){
            if(!todo)return false;
            bool done=line[0]=='☐';
            Select(h,left,left+1);Insert(h,done?"☑":"☐");
            Select(h,left+2,right);
            int* fmt=stackalloc int[29];
            new Span<int>(fmt,29).Clear();
            fmt[0]=116;fmt[1]=8;fmt[2]=done?8:0;
            gn_edit(h,SetFormat,1,(nint)fmt);
            ListIndent(h,left,true);
            Select(h,right,right);
            return true;
        }
        if(action=="Space"){
            if(a!=b||a-left>4||old!=0)return false;
            action=text[left..a] switch {"[]" or "[ ]"=>"Todo","-" or "*"=>"Bullet","#"=>"Heading",_=>""};
            if(action=="")return false;
            Select(h,left,a);Insert(h,"");right-=a-left;
            a=b=left;
        }
        if(action is "Bullet" or "Todo"){
            string prefix=action=="Todo"?(todo?"":"☐ "):(bullet?"":"• ");
            Select(h,left,left+old);Insert(h,prefix);
            if(special||line.StartsWith("☑ ")){
                Select(h,left,right+prefix.Length-old);
                FormatBlock(h,"Paragraph");
            }
            ListIndent(h,left,prefix.Length>0);
            Select(h,Math.Max(left+prefix.Length,a+prefix.Length-old),Math.Max(left+prefix.Length,b+prefix.Length-old));
            if(right-left==old)FormatBlock(h,"Paragraph");
        }else{
            if(old!=0){
                Select(h,left,left+old);Insert(h,"");
                a=Math.Max(left,a-old);b=Math.Max(left,b-old);right-=old;
            }
            bool reset=action=="Heading"?height>=245:IsCode(height);
            ListIndent(h,left,false,!reset&&action=="Code");
            Select(h,left,right);
            FormatBlock(h,reset?"Paragraph":action);
            if(right!=left)Select(h,a,b);
        }
        return true;
    }
    private static void LoadBlocks(nint h,IEnumerable<LegacyBlock> blocks,string? imageDirectory)
    {
        gn_edit(h,0xc);
        bool first=true;
        foreach(var block in blocks){
            if(!first&&block.Kind!="Image")Insert(h,"\r");
            first=false;
            string prefix=block.Kind switch {"Todo"=>block.IsChecked?"☑ ":"☐ ","Bullet"=>"• ",_=>""};
            int start=Selection(h).start;
            if(block.Kind=="Image"){
                string? name=block.ImageFileName;
                if(imageDirectory!=null&&name!=null&&Path.GetFileName(name)==name&&
                    gn_image(h,Path.Combine(imageDirectory,name))!=0){first=true;continue;}
                Insert(h,"[图片未载入] "+name);
            }else Insert(h,prefix+block.Text);
            int end=Selection(h).end;
            Select(h,start,end);
            FormatBlock(h,block.Kind,(block.IsBold?1:0)|(block.IsItalic?2:0)|(block.IsUnderline?4:0)|
                (block.IsStrikethrough||block.IsChecked?8:0));
            ListIndent(h,start,prefix.Length>0,block.Kind=="Code");
            Select(h,end,end);
        }
        gn_edit(h,0xcd);
    }
    private static LegacyBlock[] Welcome()=>
    [
        new(){Kind="Heading",Text="GlassNote · 液态玻璃便签",IsBold=true},
        new(){Kind="Todo",Text="鼠标移开自动隐藏所有按钮，保持桌面纯净",IsChecked=true},
        new(){Kind="Todo",Text="拖动到 CLion / 浏览器上方体验实时光学折射",IsBold=true},
        new(){Kind="Todo",Text="双击顶部可折叠成悬浮药丸，点图钉一键置顶"},
        new(){Kind="Todo",Text="支持 Ctrl+V 直接粘贴截图，行首输入 [] 自动变待办"},
        new(){Kind="Code",Text="Alt+N 唤出便签  ·  Alt+Shift+N 快速新建"}
    ];
}
