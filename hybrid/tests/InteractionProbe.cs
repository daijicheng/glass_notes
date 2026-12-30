using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Independent window owner. No hooks into other applications and no global input.
public sealed class PeerWindow : Form {
    public int Activations;
    protected override void WndProc(ref Message message) {
        if(message.Msg==0x86)Activations++;
        base.WndProc(ref message);
    }
}

public static class InteractionProbe {
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int l,t,r,b; }
    [StructLayout(LayoutKind.Sequential)] struct CursorState {
        public int size,flags; public IntPtr shape; public Point position;
    }
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll",SetLastError=true)] static extern bool GetCursorInfo(ref CursorState state);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int mode);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int attr,out Rect rect,int size);
    static Stopwatch clock;
    static StreamWriter log;
    static Process app;
    static PeerWindow peer;
    static IntPtr note;
    static Bitmap pixel;
    static Graphics screen;
    static int failures;
    static int Read(Point p){
        screen.CopyFromScreen(p.X,p.Y,0,0,new Size(1,1));
        return pixel.GetPixel(0,0).ToArgb() & 0xffffff;
    }
    static void Pump(int ms){
        long until=clock.ElapsedMilliseconds+ms;
        do{
            Application.DoEvents();
            if(app.HasExited)throw new Exception("Unexpected exit at "+clock.ElapsedMilliseconds);
            System.Threading.Thread.Sleep(6);
        }while(clock.ElapsedMilliseconds<until);
    }
    static void Check(string step,bool ok,string details){
        log.WriteLine("{0},{1},{2},{3}",clock.ElapsedMilliseconds,step,ok?"PASS":"FAIL",details);
        if(!ok)failures++;
    }
    static void ColorAt(string name,Point p,bool white){
        Pump(300);
        int errors=0;
        string samples="";
        for(int i=0;i<6;i++){
            if(WindowFromPoint(p)!=note)throw new Exception("BLOCKED: obscured note in "+name);
            int value=Read(p)>>16;
            samples+=" "+value;
            if(white?value<225:value<4||value>45)errors++;
            Pump(22);
        }
        Check(name,errors==0,"R="+samples);
    }
    static void Place(IntPtr after,int x,int y,int w,int h){
        if(!SetWindowPos(peer.Handle,after,x,y,w,h,0x10|0x40))throw new Exception("Cannot position fixture");
    }
    static void Observe(string step,int duration){
        Rect bounds;
        if(DwmGetWindowAttribute(peer.Handle,9,out bounds,16)!=0)throw new Exception("No frame bounds");
        var edge=new Point(bounds.r-1,bounds.t+78);
        IntPtr fg=GetForegroundWindow();
        int changes=0,shape=0,frames=0,edges=0,edgeSamples=0;
        int activations=peer.Activations;
        int prior=-1;
        var cursor=new CursorState{size=Marshal.SizeOf(typeof(CursorState))};
        int misses=0;
        bool valid=GetCursorInfo(ref cursor);
        long until=clock.ElapsedMilliseconds+duration;
        while(clock.ElapsedMilliseconds<until){
            var next=GetForegroundWindow();
            if(fg!=next){changes++;fg=next;}
            var old=cursor;
            cursor.size=Marshal.SizeOf(typeof(CursorState));
            bool sampled=GetCursorInfo(ref cursor);
            if(!sampled)misses++;
            if(valid&&sampled&&cursor.position==old.position && (cursor.shape!=old.shape||cursor.flags!=old.flags))shape++;
            valid=sampled;
            if(frames%3==0 && WindowFromPoint(edge)==peer.Handle){
                int rgb=Read(edge);
                if(prior>=0 && (Math.Abs((rgb&255)-(prior&255))>24 ||
                    Math.Abs((rgb>>16)-(prior>>16))>24 || Math.Abs(((rgb>>8)&255)-((prior>>8)&255))>24))edges++;
                prior=rgb;edgeSamples++;
            }
            frames++;Pump(8);
        }
        int acts=peer.Activations-activations;
        Check(step,changes<=1&&acts<=2&&shape<=2&&edges<=2&&edgeSamples>=5&&frames>=20&&misses<=2,
            "polls="+frames+" focusChanges="+changes+" nonClientActivations="+acts+
            " stationaryCursorChanges="+shape+" cursorFailures="+misses+" borderChanges="+edges+" borderSamples="+edgeSamples);
    }
    public static void Run(string exe,string dir){
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        var area=Screen.PrimaryScreen.Bounds;
        if(area.Width<1250||area.Height<850)throw new Exception("BLOCKED: need at least 1250x850");
        using(var background=new Form())
        using(peer=new PeerWindow())
        using(pixel=new Bitmap(1,1))
        using(screen=Graphics.FromImage(pixel))
        using(log=new StreamWriter(Path.Combine(dir,"interaction.csv"))){
            log.AutoFlush=true;
            log.WriteLine("ms,step,result,details");
            background.FormBorderStyle=FormBorderStyle.None;
            background.StartPosition=FormStartPosition.Manual;
            background.Bounds=new Rectangle(8,8,Math.Min(1550,area.Width-16),Math.Min(1100,area.Height-16));
            background.BackColor=Color.Black; background.Show(); background.Refresh();
            peer.StartPosition=FormStartPosition.Manual;
            peer.Bounds=new Rectangle(175,240,375,260);
            peer.Text="GlassNote interaction fixture";
            peer.BackColor=Color.White;peer.Show();peer.Activate();peer.Refresh();
            clock=Stopwatch.StartNew();
            app=Process.Start(new ProcessStartInfo(exe,"--bench-drag interaction-process.csv 22"){
                WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true});
            try{
                Pump(1300);app.Refresh();note=app.MainWindowHandle;
                if(note==IntPtr.Zero || app.MainWindowTitle!="GlassNote Hybrid")throw new Exception("BLOCKED: note missing");
                Pump(5700);
                Rect r;
                if(!GetWindowRect(note,out r))throw new Exception("No note bounds");
                int w=r.r-r.l,h=r.b-r.t,x=r.l+w/2,y=r.t+h/4;
                if(r.r+180>background.Right||r.b>background.Bottom)throw new Exception("BLOCKED: fixture too small for DPI");
                Point probe=new Point(r.l+3*w/4,r.t+2*h/3);
                Point uncovered=new Point(r.l+w/4,probe.Y);
                int width=w/2+105,height=h*3/4;
                Place(note,x,y,width,height);
                ColorAt("partial-white",probe,true);
                ColorAt("uncovered-black",uncovered,false);
                Observe("after-drag",1100);
                for(int i=0;i<16;i++){
                    Place(note,x+(i%8)*8,y,width,height);
                    Pump(105);
                }
                ColorAt("moving-white",probe,true);
                Place(note,r.r+15,y,width,height);
                ColorAt("moved-away",probe,false);
                Place(note,x,y,width,height);
                ColorAt("returned",probe,true);
                for(int i=0;i<10;i++){
                    Place(note,x,y,width+4*i,height+i);
                    Pump(85);
                }
                ColorAt("resized",probe,true);
                // Raise the fixture in front and leave a previously covered strip visible.
                Place(IntPtr.Zero,probe.X+45,y,width,height);
                ColorAt("raised-no-ghost",probe,false);
                Place(note,x,y,width,height);
                ColorAt("lowered",probe,true);
                ShowWindow(peer.Handle,7);
                ColorAt("minimized",probe,false);
                ShowWindow(peer.Handle,4);
                Place(note,x,y,width,height);
                ColorAt("restored",probe,true);
                using(var tip=new ToolTip()){
                    tip.Show("Transient",peer,peer.PointToClient(uncovered),450);
                    Pump(160);tip.Hide(peer);
                    ColorAt("tooltip-gone",uncovered,false);
                }
                Observe("after-restore",1400);
                // Closing the active peer can otherwise raise its sibling
                // backdrop over the test note. Pin only this probe's HWND.
                if(!SetWindowPos(note,new IntPtr(-1),0,0,0,0,0x13))throw new Exception("Pin failed");
                peer.Close();
                ColorAt("closed-no-ghost",probe,false);
                SetWindowPos(note,new IntPtr(-2),0,0,0,0,0x13);
                Check("completed",true,"size="+w+"x"+h);
                while(!app.HasExited&&clock.ElapsedMilliseconds<27000){
                    Application.DoEvents();System.Threading.Thread.Sleep(15);
                }
                if(!app.HasExited||app.ExitCode!=0)throw new Exception("App did not finish normally");
                if(failures>0)throw new Exception(failures+" interaction failures");
            }finally{
                if(!app.HasExited&&app.MainWindowHandle!=IntPtr.Zero)app.CloseMainWindow();
                app.Dispose();
            }
        }
    }
}
