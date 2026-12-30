using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Drawing;
using System.Windows.Forms;
using System.Text;
using System.Collections.Generic;
using H=System.IntPtr;

public static class RealPeers {
    [StructLayout(LayoutKind.Sequential)] struct R { public int l,t,r,b; }
    [StructLayout(LayoutKind.Sequential)] struct C { public int size,flags; public H cursor; public Point point; }
    [DllImport("user32")] static extern bool SetProcessDpiAwarenessContext(H context);
    [DllImport("user32")] static extern H GetTopWindow(H h);
    [DllImport("user32")] static extern H GetWindow(H h,int cmd);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(H h,out int id);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(H h,StringBuilder s,int n);
    [DllImport("user32")] static extern bool IsWindowVisible(H h);
    [DllImport("user32")] static extern bool ShowWindow(H h,int cmd);
    [DllImport("user32")] static extern bool GetWindowRect(H h,out R rect);
    [DllImport("user32")] static extern bool SetWindowPos(H h,H after,int x,int y,int w,int height,int flags);
    [DllImport("user32")] static extern H GetAncestor(H h,int type);
    [DllImport("user32")] static extern H WindowFromPoint(Point p);
    [DllImport("user32")] static extern int GetWindowLong(H h,int index);
    [DllImport("user32")] static extern int GetDpiForWindow(H h);
    [DllImport("user32")] static extern bool PostMessage(H h,int m,int w,int l);
    [DllImport("user32")] static extern H GetForegroundWindow();
    [DllImport("user32")] static extern bool GetCursorInfo(ref C c);
    [DllImport("dwmapi",EntryPoint="DwmGetWindowAttribute")] static extern int BorderColor(H h,int key,out int color,int bytes);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(H h,int key,out R r,int bytes);
    static H peer,note;
    static int owner,errors;
    static string token;
    static StreamWriter log;
    static HashSet<H> prior=new HashSet<H>();
    static string Title(H h){var s=new StringBuilder(512);GetWindowText(h,s,512);return s.ToString();}
    static int Pid(H h){int pid;GetWindowThreadProcessId(h,out pid);return pid;}
    static bool Own(){return peer!=H.Zero && Pid(peer)==owner && Title(peer).Contains(token);}
    static void Pause(int ms){var t=Stopwatch.StartNew();do{Application.DoEvents();Thread.Sleep(5);}while(t.ElapsedMilliseconds<ms);}
    static H Find(int pid,string name){
        for(int i=0;i<400;i++){
            for(H h=GetTopWindow(H.Zero);h!=H.Zero;h=GetWindow(h,2)){
                if(!IsWindowVisible(h)||prior.Contains(h))continue;
                if(pid!=0){if(Pid(h)==pid && Title(h).Contains("GlassNote"))return h;}
                else if(Title(h).Contains(token)){
                    int id=Pid(h);
                    using(var p=Process.GetProcessById(id))if(p.ProcessName.Equals(name,StringComparison.OrdinalIgnoreCase)){owner=id;return h;}
                }
            }
            Pause(70);
        }
        throw new Exception("No new matching window for "+name);
    }
    static void Place(H after,int x,int y,int width){
        if(!Own()||!SetWindowPos(peer,after,x,y,width,830,0x50))throw new Exception("Peer moved or closed");
    }
    static Color Pixel(int x,int y){
        using(var b=new Bitmap(1,1))using(var g=Graphics.FromImage(b)){
            g.CopyFromScreen(x,y,0,0,b.Size);return b.GetPixel(0,0);
        }
    }
    static int Delta(Color a,Color b){return Math.Max(Math.Abs(a.R-b.R),Math.Max(Math.Abs(a.G-b.G),Math.Abs(a.B-b.B)));}
    static void Check(bool ok,string msg){
        log.WriteLine((ok?"PASS ":"FAIL ")+msg);
        if(!ok){errors++;Console.WriteLine("FAIL "+msg);}
    }
    static bool Green(Color c){return c.G>150 && c.G-c.R>85 && c.G-c.B>85;}
    static void Watch(string stage,int ms,bool drag){
        int samples=0,cursors=0,borders=0,focus=0,invalid=0,red=0,blue=0,holes=0;
        C last=new C(),c=new C{size=Marshal.SizeOf(typeof(C))};
        H active=GetForegroundWindow();
        R b;if(DwmGetWindowAttribute(peer,9,out b,16)!=0)throw new Exception("DWM bounds");
        var edge=new Point(b.r-1,b.t+180);
        int accent,changes=0;
        bool supported=BorderColor(peer,34,out accent,4)==0;
        Color prev=Pixel(edge.X,edge.Y);
        var sw=Stopwatch.StartNew();
        do{
            c.size=Marshal.SizeOf(typeof(C));
            if(!GetCursorInfo(ref c))invalid++;
            else{
                if(samples>0 && last.point==c.point && (last.cursor!=c.cursor||last.flags!=c.flags))cursors++;
                last=c;
            }
            H f=GetForegroundWindow();if(f!=active)focus++;active=f;
            int current;
            if(supported && BorderColor(peer,34,out current,4)==0 && current!=accent){changes++;accent=current;}
            var color=Pixel(edge.X,edge.Y);if(Delta(prev,color)>26)borders++;prev=color;
            if(drag){
                var d=GetDpiForWindow(note)/96.0;
                Color p=Pixel(400+(int)(178*d),240+(int)(165*d));
                if(Green(p))holes++;
                if(p.R-p.B>80)red++;if(p.B-p.R>80)blue++;
            }
            samples++;Pause(8);
        }while(sw.ElapsedMilliseconds<ms);
        Check(samples>=ms/100 && cursors<3 && borders<3 && changes<3 && focus<3 && invalid<3 && holes==0,
            stage+" samples="+samples+" cursor="+cursors+" border="+borders+" accent="+(supported?changes.ToString():"unsupported")+" focus="+focus+" invalid="+invalid+" holes="+holes+" red="+red+" blue="+blue);
        if(drag && browser)Check(red>=3 && blue>=3,"animated page through moving glass");
    }
    // Compare the same edge through the lens and below it in one screen copy.
    // A signed error reverses with the sweep direction if the capture lags.
    static int Edge(Bitmap b,int y){
        for(int x=b.Width/7;x<6*b.Width/7;x+=2){
            Color c=b.GetPixel(x,y);
            if(c.G-Math.Max(c.R,c.B)<60)return x;
        }
        return 6*b.Width/7;
    }
    static void Sweep(R r,string folder){
        int w=r.r-r.l,y=r.t+(r.b-r.t)*3/4;
        var moving=new List<int>();
        int stops=0,worst=0;
        using(var b=new Bitmap(w,r.b+40-y))
        using(var g=Graphics.FromImage(b))
        using(var csv=new StreamWriter(Path.Combine(folder,"motion.csv"))){
            csv.WriteLine("leg,ms,through,below,error");
            int start=w/4;
            Place(H.Zero,r.l+start,100,1060);Pause(350);
            int[] end={3*w/4,w/3,w+45,w/2};
            for(int leg=0;leg<end.Length;leg++){
                int ms=Math.Abs(end[leg]-start)*1000/470;
                var sw=Stopwatch.StartNew();
                bool stopped=false;
                while(true){
                    int t=(int)sw.ElapsedMilliseconds;
                    if(!stopped){
                        Place(H.Zero,r.l+start+(end[leg]-start)*Math.Min(t,ms)/ms,100,1060);
                        stopped=t>=ms;
                    }
                    Pause(9);
                    g.CopyFromScreen(r.l,y,0,0,b.Size);
                    int a=Edge(b,0),outside=Edge(b,b.Height-1),diff=a-outside;
                    csv.WriteLine("{0},{1},{2},{3},{4}",leg,t,a,outside,diff);
                    if(t<ms)moving.Add(Math.Abs(diff));
                    if(t>ms+160)worst=Math.Max(worst,Math.Abs(diff));
                    if(t>ms+380){
                        Check(Math.Abs(outside-Math.Min(end[leg]+10,6*w/7))<24,"external edge leg="+leg+" x="+outside);
                        stops++;break;
                    }
                }
                start=end[leg];
            }
        }
        moving.Sort();
        int p90=moving[moving.Count*9/10];
        Check(moving.Count>=32&&p90<=32&&worst<=12&&stops==4,"motion samples="+moving.Count+" p90="+p90+" max="+moving[moving.Count-1]+" stoppedMax="+worst);
    }
    // Move the native application independently of CopyFromScreen's frame pacing.
    // Three abrupt stops per speed; reverse on the other nine turns without waiting.
    static void FastSweep(R r,string folder){
        int w=r.r-r.l,y=r.t+(r.b-r.t)*3/4;
        if((GetWindowLong(note,-20)&8)==0)throw new Exception("Not pinned");
        using(var b=new Bitmap(w,r.b+40-y))
        using(var g=Graphics.FromImage(b))
        using(var csv=new StreamWriter(Path.Combine(folder,"fast.csv"))){
            csv.WriteLine("speed,leg,ms,sinceStop,through,below,error");
            foreach(int speed in new[]{1100,2100}){
                int lo=w/5,hi=w-lo,duration=(hi-lo)*1000/speed;
                var errorsPx=new List<int>();
                int turns=0,settled=0,worstStop=0;
                Place(H.Zero,r.l+lo,100,1060);Pause(320);
                for(int burst=0;burst<3;burst++){
                    int a=burst==1?hi:lo,z=burst==1?lo:hi;
                    int end=duration*4;
                    Place(H.Zero,r.l+a,100,1060);Pause(180);
                    Exception failure=null;
                    int stop=-1;
                    var clock=Stopwatch.StartNew();
                    var mover=new Thread(new ThreadStart(delegate{
                        try{
                            while(true){
                                int t=(int)clock.ElapsedMilliseconds;
                                int leg=Math.Min(t/duration,3),u=Math.Min(t,end)-leg*duration;
                                int pos=(leg%2==0?a:z)+(leg%2==0?z-a:a-z)*u/duration;
                                if(!Own()||!SetWindowPos(peer,H.Zero,r.l+pos,100,0,0,0x15))
                                    throw new Exception("Lost test peer");
                                if(t>=end)break;
                                Thread.Sleep(6);
                            }
                        }catch(Exception ex){failure=ex;}
                        finally{Interlocked.Exchange(ref stop,(int)clock.ElapsedMilliseconds);}
                    }));
                    mover.IsBackground=true;mover.Start();
                    int lastBad=-1,seenLo=w,seenHi=0,goodAt=-1;
                    try{
                        do{
                            Application.DoEvents();
                            g.CopyFromScreen(r.l,y,0,0,b.Size);
                            int t=(int)clock.ElapsedMilliseconds,st=Volatile.Read(ref stop);
                            int since=st<0?-1:t-st;
                            int inside=Edge(b,0),outside=Edge(b,b.Height-1),diff=inside-outside;
                            csv.WriteLine("{0},{1},{2},{3},{4},{5},{6}",speed,burst*4+Math.Min(t/duration,3),t,since,inside,outside,diff);
                            if(since<0){
                                errorsPx.Add(Math.Abs(diff));
                                seenLo=Math.Min(seenLo,outside);seenHi=Math.Max(seenHi,outside);
                                if(t>=duration&&t%duration<50)turns++;
                            }else{
                                if(Math.Abs(diff)>10||Math.Abs(outside-a-10)>22){lastBad=since;goodAt=-1;}
                                else if(goodAt<0)goodAt=since;
                                if(since>=320)break;
                            }
                            if(t>end+2000)throw new Exception("Motion timeout");
                            Thread.Sleep(1);
                        }while(true);
                    }finally{mover.Join();}
                    if(failure!=null)throw failure;
                    Check(seenHi-seenLo>(hi-lo)*0.65 && goodAt>=0 && lastBad<120,
                        "stop speed="+speed+" burst="+burst+" settledMs="+goodAt+" lastBadMs="+lastBad);
                    settled++;worstStop=Math.Max(worstStop,goodAt);
                }
                errorsPx.Sort();
                int p90=errorsPx[errorsPx.Count*9/10],peak=errorsPx[errorsPx.Count-1];
                Check(settled==3&&turns>=6&&errorsPx.Count>=35&&p90<=speed/25&&peak<=speed/10,
                    "fast speed="+speed+" samples="+errorsPx.Count+" p90="+p90+" max="+peak+" worstStopMs="+worstStop);
            }
        }
    }
    static bool browser;
    static void Pin(bool state){
        int dpi=GetDpiForWindow(note);
        int pt=(225*dpi/96)|((31*dpi/96)<<16);
        PostMessage(note,513,1,pt);PostMessage(note,514,0,pt);Pause(160);
        Check(((GetWindowLong(note,-20)&8)!=0)==state,"pin="+state);
    }
    static void Sample(string stage,Point p,H expected,bool green){
        H top=GetAncestor(WindowFromPoint(p),2);
        Color c=Pixel(p.X,p.Y);
        bool fallback=Delta(c,Color.FromArgb(223,230,238))<4;
        bool validPage=!browser||green||Math.Abs(c.R-c.B)>80;
        Check(top==expected && Green(c)==green && !fallback && validPage,stage+" top="+(top==note?"note":top==peer?"peer":"other")+" rgb="+c.ToArgb().ToString("X8"));
    }
    public static void Run(string exe,string folder,string id,string program,string args,string name,int cycles,bool unpinned,bool fast){
        SetProcessDpiAwarenessContext((H)(-4));
        token=id;browser=name=="msedge";errors=0;prior.Clear();peer=H.Zero;
        using(log=new StreamWriter(Path.Combine(folder,"observations.txt")){AutoFlush=true})
        using(var back=new Form{StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(0,0,1550,1050),BackColor=Color.Lime,FormBorderStyle=FormBorderStyle.None,ShowInTaskbar=false}){
            if(Screen.PrimaryScreen.Bounds.Width<1600||Screen.PrimaryScreen.Bounds.Height<1024)throw new Exception("Need 1600x1024 desktop");
            back.Show();Pause(150);
            for(H h=GetTopWindow(H.Zero);h!=H.Zero;h=GetWindow(h,2))prior.Add(h);
            Process.Start(new ProcessStartInfo(program,args){UseShellExecute=false}).Dispose();
            peer=Find(0,name);
            try{
                ShowWindow(peer,9);Place(H.Zero,30,40,1340);Pause(1200);
                int seconds=18+cycles*6+(fast?11:0);
                using(var app=Process.Start(new ProcessStartInfo(exe,"--bench-drag process.csv "+seconds){WorkingDirectory=folder,UseShellExecute=false})){
                    note=Find(app.Id,"GlassNote");Pause(250);
                    SetWindowPos(note,H.Zero,0,0,0,0,3);
                    Place(note,30,40,1340);
                    SetWindowPos(back.Handle,peer,0,0,0,0,0x13);
                    Pin(true);
                    if(unpinned)Pin(false);
                    Pause(unpinned?1800:1960);Watch("drag",3250,true);Pause(850);
                    R r;GetWindowRect(note,out r);
                    int w=r.r-r.l,y=r.t+(r.b-r.t)*3/4;
                    var left=new Point(r.l+w/4,y);var right=new Point(r.l+w*3/4,y);
                    Check(r.l>450,"handoff x="+r.l+" width="+w);
                    Sample("released",right,note,false);Watch("released",850,false);if(!unpinned)Pin(false);
                    for(int i=0;i<cycles;i++){
                        Place(note,r.l+w/2,110,1060);SetWindowPos(note,H.Zero,0,0,0,0,3);Pause(400);
                        Sample("exposed",left,note,true);Sample("behind",right,note,false);
                        Place(H.Zero,r.l+w/2,110,1060);SetWindowPos(note,peer,0,0,0,0,0x13);Pause(300);
                        Sample("occluded",right,peer,false);Sample("visible",left,note,true);
                        Pin(true);Place(H.Zero,r.l+w/2,110,1060);Pause(300);
                        Sample("pinned",right,note,false);
                        if(i==0){Sweep(r,folder);if(fast)FastSweep(r,folder);}
                        for(int j=0;j<=20;j++){Place(H.Zero,r.l+w/2+(w/2+60)*j/20,110,1060+j*3);Pause(19);}
                        Pause(300);Sample("moved clear",right,note,true);
                        Place(H.Zero,40,60,1320);Pause(350);Sample("returned",right,note,false);
                        ShowWindow(peer,6);Pause(400);Sample("minimized",right,note,true);
                        ShowWindow(peer,9);Pause(400);Sample("restored",right,note,false);
                        Pin(false);Place(note,40,60,1320);SetWindowPos(note,H.Zero,0,0,0,0,3);Pause(250);Watch("unpin",580,false);
                    }
                    if(!Own())throw new Exception("Peer identity changed");
                    Pin(true);PostMessage(peer,16,0,0);Pause(700);
                    Sample("closed",right,note,true);
                    var until=Stopwatch.StartNew();
                    while(!app.HasExited&&until.ElapsedMilliseconds<(seconds+5)*1000)Pause(40);
                    if(!app.HasExited||app.ExitCode!=0)throw new Exception("Bench timeout or failure");
                }
            }finally{if(Own())PostMessage(peer,16,0,0);}
        }
        if(errors!=0)throw new Exception(errors+" real app assertions failed");
    }
}
