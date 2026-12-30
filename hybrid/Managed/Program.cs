using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

[JsonSerializable(typeof(Document))]
[JsonSerializable(typeof(LegacyDatabase))]
[JsonSerializable(typeof(LegacySettings))]
internal partial class Storage : JsonSerializerContext;

internal static unsafe partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Recipe(float Blur, float R, float G, float B, float Alpha,
        float Thickness, float Distance, float Ior, float Dispersion, float Glare, float Fresnel, float Edge, float BlurEdge);

    private static readonly Recipe[] Styles =
    [
        new(16,18/255f,24/255f,36/255f,88/255f,12.5f,.024f,1.42f,2.4f,.72f,.22f,.6f,1),
        new(26,18/255f,36/255f,62/255f,136/255f,12,.022f,1.42f,2.2f,.75f,.24f,.35f,1),
        new(28,1,232/255f,166/255f,128/255f,11.5f,.02f,1.42f,1.8f,.72f,.2f,.6f,1),
        new(30,245/255f,248/255f,1,132/255f,11.5f,.02f,1.42f,1.8f,.75f,.22f,.6f,1),
        new(26,14/255f,18/255f,26/255f,164/255f,12,.022f,1.42f,2,.72f,.22f,.35f,1),
        new(2.8f,1,1,1,14/255f,28,.07f,1.5f,11,.95f,.3f,.55f,1)
    ];

    [StructLayout(LayoutKind.Sequential, Pack=4)]
    private struct EditStream
    {
        public nuint Cookie;
        public uint Error;
        public delegate* unmanaged<nuint,byte*,int,int*,uint> Callback;
    }
    private struct Stats { public uint Draws, Updates, Wgc, Drag, Windows, Layers, Opened, Errors; }

    [LibraryImport("GlassEngine")]
    private static partial int gn_run(Recipe* styles, int count, int seconds, int flags, delegate* unmanaged<nint,int,int,int> notify,delegate* unmanaged<nint,char*,int> picture);
    [LibraryImport("GlassEngine")]
    private static partial void gn_position(nint host,int* values,int restore);
    [LibraryImport("GlassEngine")]
    private static partial nint gn_edit(nint h, uint msg, nint w=0, nint l=0);
    [LibraryImport("GlassEngine")]
    private static partial void gn_stats(nint h, Stats* output);
    [LibraryImport("user32.dll",EntryPoint="MessageBoxW",StringMarshalling=StringMarshalling.Utf16)]
    private static partial int Alert(nint parent, string text, string caption, uint type);

    private static readonly string Portable=Path.Combine(AppContext.BaseDirectory,"GlassNoteHybridData");
    private static readonly string Folder = Directory.Exists(Portable) ? Portable :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GlassNote.HybridV3");
    [LibraryImport("user32.dll",EntryPoint="FindWindowW",StringMarshalling=StringMarshalling.Utf16)]
    private static partial nint FindShell(string name,string? caption);
    [LibraryImport("user32.dll",EntryPoint="PostMessageW")]
    private static partial int Summon(nint window,uint message,nint w,nint l);
    private static readonly Dictionary<nint,int> Index=new();
    private static string FileFor(int index)=>Path.Combine(Folder,$"note-{index:D6}.json");
    private static MemoryStream? stream;
    private static StreamWriter? log;
    private static readonly Stopwatch Time = Stopwatch.StartNew();
    private static bool editPassed;
    private static Stats stats;
    private static int seconds;

    [UnmanagedCallersOnly]
    private static uint Transfer(nuint input,byte* data,int count,int* transferred)
    {
        try
        {
            var bytes = new Span<byte>(data,count);
            if(input==1) *transferred=stream!.Read(bytes);
            else {stream!.Write(bytes); *transferred=count;}
            return 0;
        }
        catch {return 1;}
    }

    private static byte[] Rtf(nint host,byte[]? load=null)
    {
        using var buffer = load==null ? new MemoryStream() : new MemoryStream(load,false);
        stream=buffer;
        try
        {
            EditStream state=new(){Cookie=load==null?0u:1u,Callback=&Transfer};
            gn_edit(host,load==null?0x44au:0x449u,2,(nint)(&state));
            if(state.Error!=0)throw new IOException($"RichEdit stream error {state.Error}");
            return load??buffer.ToArray();
        }
        finally {stream=null;}
    }

    private static void Save(nint h,int style)
    {
        if(log!=null)return;
        var bytes=Rtf(h);
        if(!bytes.AsSpan().StartsWith(@"{\rtf"u8))throw new IOException("Invalid RTF");
        var placement=new int[6];
        fixed(int* p=placement)gn_position(h,p,0);
        int id=Index[h];
        var text=Text(h);
        long stamp=Catalog.TryGetValue(id,out var old)&&old.Text==text&&old.Style==style?old.Modified:DateTime.Now.Ticks;
        Commit(id,new Document(style,bytes,placement,text,true,false,stamp));
    }

    private static int Shortcut(nint h,int key)
    {
        if(key=='A'){gn_edit(h,0xb1,0,-1);return 1;}
        string? block=key switch {'T'=>"Todo",256=>"Bullet",257=>"Heading",258=>"Code",259=>"Space",260=>"Enter",261=>"Check",263=>"Back",_=>null};
        if(block!=null)return Paragraph(h,block)?1:0;
        if(key=='V'&&gn_image(h,null)!=0)return 1;
        uint command=key switch {'C'=>0x301,'X'=>0x300,'V'=>0x302,'Z'=>0x304,'Y'=>0x454,_=>0};
        if(command!=0){gn_edit(h,command);return 1;}
        int flag=key switch {'B'=>1,'I'=>2,'U'=>4,262=>8,_=>0};
        if(flag==0)return 0;
        int* format=stackalloc int[29];
        new Span<int>(format,29).Clear();
        format[0]=116; // CHARFORMAT2W
        gn_edit(h,0x43a,1,(nint)format);
        format[1]=flag;
        format[2]^=flag;
        gn_edit(h,0x444,1,(nint)format);
        return 1;
    }

    [UnmanagedCallersOnly]
    private static int Notify(nint h,int kind,int value)
    {
        try
        {
            switch(kind)
            {
                case 1:
                    Index[h]=value;
                    int style=log!=null?5:StyleOf(preferences.DefaultStyle);
                    var path=FileFor(value);
                    if(log==null&&File.Exists(path))
                    {
                        var document=Read(value);
                        if(document.Style is <0 or >5 || document.Deleted)throw new InvalidDataException();
                        if(document.Blocks!=null)LoadBlocks(h,document.Blocks,Path.Combine(Folder,"images"));
                        else if(document.Rtf.AsSpan().StartsWith(@"{\rtf"u8)){Rtf(h,document.Rtf);RestoreImages(h);}
                        else throw new InvalidDataException();
                        if(document.Placement is {Length:>=5} pos){
                            var v=new int[7];
                            Array.Copy(pos,v,Math.Min(7,pos.Length));
                            fixed(int* ptr=v)gn_position(h,ptr,1);
                        }
                        style=document.Style;
                    }
                    else if(value==0&&log==null)LoadBlocks(h,Welcome(),null);
                    else if(log!=null)Insert(h,"GlassNote test");
                    else LoadBlocks(h,[new(){Kind="Heading",IsBold=true},new()],null);
                    Summary(h);
                    gn_edit(h,0xb1,0,0);
                    return style+1;
                case 2: Save(h,value);break;
                case 3:
                    if(value==1)
                    {
                        gn_edit(h,0xb1,0,-1);
                        fixed(char* p="GlassNote test 中文")gn_edit(h,0xc2,1,(nint)p);
                        gn_edit(h,0xb1,0,9);
                        Shortcut(h,'B');
                        Select(h,0,-1);
                        FormatBlock(h,"Heading",1);
                        byte[] saved=Rtf(h);
                        var copy=new Document(5,saved);
                        byte[] json=JsonSerializer.SerializeToUtf8Bytes(copy,Storage.Default.Document);
                        saved=JsonSerializer.Deserialize(json,Storage.Default.Document)!.Rtf;
                        gn_edit(h,0xc,0,0);
                        Rtf(h,saved);
                        char* text=stackalloc char[128];
                        text[0]='\0';
                        gn_edit(h,0xd,128,(nint)text);
                        gn_edit(h,0xb1,0,9);
                        int* fmt=stackalloc int[29];
                        new Span<int>(fmt,29).Clear();
                        fmt[0]=116;
                        gn_edit(h,0x43a,1,(nint)fmt);
                        editPassed=new string(text)=="GlassNote test 中文" && (fmt[2]&1)!=0;
                        gn_edit(h,0xb1,0,0);
                    }
                    Stats current=default;
                    gn_stats(h,&current);
                    stats=current;
                    using(var p=Process.GetCurrentProcess())
                        log!.WriteLine($"{value},{Time.ElapsedMilliseconds},{p.WorkingSet64},{p.PrivateMemorySize64},{p.TotalProcessorTime.TotalMilliseconds:F0},{stats.Draws},{stats.Updates},{stats.Wgc},{editPassed},{stats.Drag},{stats.Windows},{stats.Layers},{stats.Opened},{stats.Errors}");
                    break;
                case 4:return Shortcut(h,value);
                case 5:ListRows(h);break;
                case 6:
                    if(log!=null||!Catalog.ContainsKey(value))return 0;
                    var d=Read(value);
                    Commit(value,d with{Deleted=!d.Deleted,Open=false});break;
                case 7:
                    if(log==null&&Catalog.TryGetValue(value,out var info)&&!info.Deleted)
                        Commit(value,Read(value) with{Open=false});
                    break;
                case 8:return !Catalog.TryGetValue(value,out var entry)?0:entry.Deleted?-1:entry.Open?2:1;
                case 9:ToggleStartup();break;
                case 10:
                    Directory.CreateDirectory(Folder);
                    Process.Start(new ProcessStartInfo(Folder){UseShellExecute=true});break;
                case 11:return !isolated&&Startup()?1:0;
                case 12:Summary(h);break;
            }
            return 1;
        }
        catch(Exception e)
        {
            try {log?.WriteLine(e.Message);}catch(IOException){}
            return 0;
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if(args is ["--bench" or "--bench-drag" or "--bench-multi",var path,var duration]&&int.TryParse(duration,out seconds)&&seconds is >=8 and <=600)
            {
                if(args[0]=="--bench-drag")seconds=-seconds;
                log=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){AutoFlush=true};
                log.WriteLine("second,ms,workingSet,privateBytes,cpuMs,draws,updates,wgc,editRoundTrip,dragFrames,windows,layerDraws,sessionStarts,captureErrors");
            }
            else if(args is ["--tray"])tray=true;
            else if(args is ["--isolated"] or ["--isolated","--import",_])isolated=true;
            else if(args.Length>0&&args is not ["--import",_])return 2;
            isolated|=log!=null;
            if(isolated&&log==null&&!Directory.Exists(Portable))return 2;
            using var instance=new Mutex(true,isolated?null:@"Local\GlassNote.Hybrid.V3",out bool first);
            if(!first){
                var shell=FindShell("GlassNote.Hybrid.V3.Shell",null);
                return args.Length==0&&shell!=0&&Summon(shell,0x8047,0,0)!=0?0:3;
            }
            if(log==null){
                if(args.Length>=2&&args[^2]=="--import")Import(args[^1]);
                LoadCatalog();
            }else count=args[0]=="--bench-multi"?0:1;
            int flags=(isolated?1:0)|(tray?2:0)|(preferences.AdaptiveTextContrast?4:0);
            int hr;
            fixed(Recipe* styles=Styles)hr=gn_run(styles,count,seconds,flags,&Notify,&AddPicture);
            if(hr<0)throw new InvalidOperationException($"Native HRESULT 0x{hr:X8}");
            if(log!=null&&count==0&&(stats.Windows<2||stats.Layers==0))return 5;
            return log==null || (editPassed&&stats.Draws>0&&stats.Updates>0&&(seconds>0||stats.Drag>=20))?0:4;
        }
        catch(Exception e)
        {
            if(log!=null)log.WriteLine(e);
            else if(!isolated)Alert(0,e.Message,"GlassNote Hybrid",16);
            return 1;
        }
        finally {log?.Dispose();}
    }
}
