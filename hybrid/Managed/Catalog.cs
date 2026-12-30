using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

internal sealed class LegacyBlock
{
    public string Kind{get;set;}="Paragraph";
    public string Text{get;set;}="";
    public bool IsChecked{get;set;}
    public bool IsBold{get;set;}
    public bool IsItalic{get;set;}
    public bool IsUnderline{get;set;}
    public bool IsStrikethrough{get;set;}
    public string? ImageFileName{get;set;}
}
internal sealed class LegacyNote
{
    public string Style{get;set;}="Dark";
    public int X{get;set;}=int.MinValue;
    public int Y{get;set;}=int.MinValue;
    public double Width{get;set;}=340;
    public double Height{get;set;}=550;
    public bool IsPinned{get;set;}
    public bool IsCollapsed{get;set;}
    public bool IsDeleted{get;set;}
    public bool IsOpen{get;set;}=true;
    public DateTime UpdatedAt{get;set;}
    public LegacyBlock[] Blocks{get;set;}=[];
}
internal sealed class LegacySettings
{
    public bool AdaptiveTextContrast{get;set;}=true;
    public string DefaultStyle{get;set;}="Dark";
}
internal sealed class LegacyDatabase
{
    public LegacyNote[] Notes{get;set;}=[];
    public LegacySettings Settings{get;set;}=new();
}
internal sealed record Document(int Style,byte[] Rtf,int[]? Placement=null,string Text="",bool Open=true,
    bool Deleted=false,long Modified=0,LegacyBlock[]? Blocks=null);
internal sealed record Info(int Style,string Text,bool Open,bool Deleted,long Modified,bool Pinned);
internal static unsafe partial class Program
{
    private static readonly Dictionary<int,Info> Catalog=new();
    private static LegacySettings preferences=new();
    private static readonly string[] Names=["Clear","Regular","Amber","Frosted","Dark","Lens"];
    private static int StyleOf(string name)=>Array.IndexOf(Names,name) is int i&&i>=0?i:4;
    private static int count;
    private static bool tray,isolated;
    private const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupName="GlassNoteHybridV3";
    private static bool Startup()
    {
        using var key=Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(StartupName) is string;
    }
    private static void ToggleStartup()
    {
        if(isolated)return;
        using var key=Registry.CurrentUser.CreateSubKey(RunKey,true);
        if(Startup())key.DeleteValue(StartupName,false);
        else key.SetValue(StartupName,"\""+Environment.ProcessPath+"\" --tray");
    }
    private static void Remember(int id,Document d)=>Catalog[id]=new(d.Style,d.Text,d.Open,d.Deleted,d.Modified,d.Placement is {Length:>=5} p&&p[4]!=0);
    private static Document Read(int id)=>JsonSerializer.Deserialize(File.ReadAllBytes(FileFor(id)),Storage.Default.Document)
        ??throw new InvalidDataException("无法读取便签");
    private static void Commit(int id,Document d)
    {
        if(log!=null)return;
        var path=FileFor(id);
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(path+".tmp",JsonSerializer.SerializeToUtf8Bytes(d,Storage.Default.Document));
        File.Move(path+".tmp",path,true);
        Remember(id,d);
    }
    // Import into a new data set only. Do not mutate the source JSON or images.
    private static void Import(string path)
    {
        if(Catalog.Count!=0)throw new IOException("目标目录已有便签，请使用新的空便携目录导入。");
        var db=JsonSerializer.Deserialize(File.ReadAllBytes(path),Storage.Default.LegacyDatabase)
            ??throw new InvalidDataException("无效的旧版数据库");
        var origin=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,"images");
        var stage=Folder+".import-"+Guid.NewGuid().ToString("N");
        var images=Path.Combine(stage,"images");
        Directory.CreateDirectory(images);
        int id=0;
        foreach(var note in db.Notes){
            foreach(var b in note.Blocks){
                if(b.Kind!="Image"||string.IsNullOrWhiteSpace(b.ImageFileName))continue;
                string name=b.ImageFileName;
                if(Path.GetFileName(name)!=name||name.Contains(':')||name is "." or "..")throw new InvalidDataException("无效的图片文件名");
                var file=Path.Combine(origin,name);
                if(!File.Exists(file))throw new FileNotFoundException("原始图片不存在",file);
                File.Copy(file,Path.Combine(images,name),true);
            }
            int[] bounds=[note.X,note.Y,(int)Math.Clamp(note.Width,316,1280)+16,
                (int)Math.Clamp(note.Height,230,1120)+16,note.IsPinned?1:0,note.IsCollapsed?1:0,1];
            var d=new Document(StyleOf(note.Style),[],bounds,string.Join("\r",note.Blocks.Select(b=>b.Text)),
                note.IsOpen,note.IsDeleted,note.UpdatedAt.Ticks,note.Blocks);
            File.WriteAllBytes(Path.Combine(stage,Path.GetFileName(FileFor(id++))),JsonSerializer.SerializeToUtf8Bytes(d,Storage.Default.Document));
        }
        File.WriteAllBytes(Path.Combine(stage,"settings.json"),JsonSerializer.SerializeToUtf8Bytes(db.Settings,Storage.Default.LegacySettings));
        Directory.CreateDirectory(Folder);
        if(Directory.EnumerateFileSystemEntries(Folder).Any())throw new IOException("请导入到空目录。");
        foreach(var f in Directory.EnumerateFileSystemEntries(stage))
        {
            var dest=Path.Combine(Folder,Path.GetFileName(f));
            if(Directory.Exists(f))Directory.Move(f,dest);else File.Move(f,dest);
        }
        Directory.Delete(stage);
    }
    private static void LoadCatalog()
    {
        if(!Directory.Exists(Folder))return;
        var settings=Path.Combine(Folder,"settings.json");
        if(File.Exists(settings))preferences=JsonSerializer.Deserialize(File.ReadAllBytes(settings),Storage.Default.LegacySettings)??new();
        foreach(var path in Directory.EnumerateFiles(Folder,"note-??????.json")){
            if(!int.TryParse(Path.GetFileNameWithoutExtension(path).AsSpan(5),out int i))continue;
            Remember(i,Read(i));count=Math.Max(count,i+1);
        }
    }
    [LibraryImport("GlassEngine",StringMarshalling=StringMarshalling.Utf16)]
    private static partial void gn_row(nint h,int id,int style,int deleted,string title,string detail,string text,string time);
    [LibraryImport("GlassEngine",StringMarshalling=StringMarshalling.Utf16)]
    private static partial int gn_picture(nint h,string? source,string dest,string token,int restore);
    private static string Token(uint id)
    {
        Span<char> tag=stackalloc char[10];
        tag[0]=tag[9]='\ue010';
        for(int i=1;i<=8;i++){tag[i]=(char)(0xe000+(id&15));id>>=4;}
        return new string(tag);
    }
    private static string PicturePath(uint id)=>Path.Combine(Folder,"images",$"picture-{id:x8}.png");
    private static int gn_image(nint h,string? source)
    {
        if(log!=null)return 0;
        var id=BitConverter.ToUInt32(Guid.NewGuid().ToByteArray());
        while(File.Exists(PicturePath(id)))id++;
        Directory.CreateDirectory(Path.Combine(Folder,"images"));
        return gn_picture(h,source,PicturePath(id),Token(id),0);
    }
    private static void RestoreImages(nint h)
    {
        var text=Text(h);
        for(int n=0;n+10<=text.Length;n++){
            if(text[n]!='\ue010'||text[n+9]!='\ue010')continue;
            uint id=0;
            for(int j=8;j>=1;j--)id=(id<<4)|(uint)(text[n+j]-0xe000);
            if(Token(id)!=text.Substring(n,10)||!File.Exists(PicturePath(id)))continue;
            if(gn_picture(h,PicturePath(id),PicturePath(id),Token(id),1)==0)
                throw new InvalidDataException("图片加载失败");
            n+=9;
        }
    }
    [UnmanagedCallersOnly]
    private static int AddPicture(nint h,char* file)
    {
        try{return gn_image(h,new string(file));}catch{return 0;}
    }
    [LibraryImport("GlassEngine",StringMarshalling=StringMarshalling.Utf16)]
    private static partial void gn_summary(nint h,string title,int pending);
    private static string Title(string text)=>text.Split('\r',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).FirstOrDefault(s=>!s.StartsWith('\ue010'))??(text.Contains('\ue010')?"图片便签":"新建便签");
    private static void Summary(nint h)
    {
        string text=Text(h);
        gn_summary(h,Title(text),text.Split('\r').Count(s=>s.StartsWith("☐ ")));
    }
    private static void ListRows(nint h)
    {
        foreach(var (id,row) in Catalog){
            var lines=row.Text.Split('\r',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            var detail=lines.Length>1?lines[1]:"点击继续编辑…";
            if(detail.StartsWith('\ue010'))detail="[图片]";
            gn_row(h,id,row.Style,(row.Deleted?1:0)|(row.Pinned?2:0),Title(row.Text),detail,row.Text,
                new DateTime(row.Modified).ToString("yyyy-MM-dd HH:mm:ss"));
        }
    }
}
