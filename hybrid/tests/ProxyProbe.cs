using System;
using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Threading;
using H=System.IntPtr;
public static class ProxyProbe {
    [StructLayout(LayoutKind.Sequential)] struct Props {
        public int flags;
        public Rectangle dest,src;
        public byte opacity;
        public int visible,client;
    }
    [DllImport("user32")] static extern bool SetProcessDpiAwarenessContext(H context);
    [DllImport("user32")] static extern H GetWindow(H h,int cmd);
    [DllImport("user32")] static extern H FindWindowEx(H p,H after,string cls,string title);
    [DllImport("user32")] static extern bool SetWindowPos(H h,H after,int x,int y,int w,int height,int flags);
    [DllImport("user32")] static extern bool GetWindowRect(H h,out Rectangle r);
    [DllImport("user32")] static extern bool IsWindowVisible(H h);
    [DllImport("dwmapi")] static extern int DwmRegisterThumbnail(H dest,H src,out H thumb);
    [DllImport("dwmapi")] static extern int DwmUpdateThumbnailProperties(H thumb,ref Props props);
    [DllImport("dwmapi")] static extern int DwmUnregisterThumbnail(H thumb);
    [DllImport("user32")] static extern bool PrintWindow(H h,H dc,int flags);
    [DllImport("user32")] static extern bool PostMessage(H h,int msg,int w,int l);
    static int Pack(Point p){return (p.X&65535)|(p.Y<<16);}
    static int Delta(Color a,Color b){
        return Math.Max(Math.Abs(a.R-b.R),Math.Max(Math.Abs(a.G-b.G),Math.Abs(a.B-b.B)));
    }
    static void Pump(int ms){var t=Stopwatch.StartNew();do{Application.DoEvents();Thread.Sleep(10);}while(t.ElapsedMilliseconds<ms);}
    public static void Run(string exe,string dir,bool tall,bool pointer){
        SetProcessDpiAwarenessContext((H)(-4));
        int height=tall?1200:1000;
        if(Screen.PrimaryScreen.Bounds.Width<1400||Screen.PrimaryScreen.Bounds.Height<height)
            throw new Exception("Not enough space for the drag preview");
        H shell=H.Zero;
        while((shell=FindWindowEx(H.Zero,shell,"WorkerW",null))!=H.Zero)
            if(IsWindowVisible(shell)&&FindWindowEx(shell,H.Zero,"SHELLDLL_DefView",null)!=H.Zero)break;
        if(shell==H.Zero)shell=FindWindowEx(H.Zero,H.Zero,"Progman",null);
        if(shell==H.Zero)throw new Exception("Missing desktop");
        using(var mask=new Form{StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(0,0,1400,height),BackColor=Color.Black,FormBorderStyle=FormBorderStyle.None,TopMost=true})
        using(var preview=new Form{StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(0,0,1400,height),BackColor=Color.Magenta,FormBorderStyle=FormBorderStyle.None,TopMost=true})
        using(var p=Process.Start(new ProcessStartInfo(exe,pointer?"--bench proxy.csv 8":"--bench-drag proxy.csv 8"){WorkingDirectory=dir,UseShellExecute=false})){
            mask.Controls.Add(new Panel{Bounds=new Rectangle(640,0,760,height),BackColor=Color.FromArgb(223,230,238)});
            mask.Show();Pump(800);p.Refresh();
            H note=p.MainWindowHandle;
            if(note==H.Zero||p.MainWindowTitle!="GlassNote Hybrid")throw new Exception("Missing note");
            if(tall && !SetWindowPos(note,H.Zero,0,0,508,824,0x16))
                throw new Exception("Cannot set tall note bounds");
            // The immediate predecessor can be a transient hidden IME window.
            // Anchor only to the last visible sibling above the desktop.
            bool placed=false;
            for(int attempt=0;attempt<4&&!placed;attempt++){
                H before=GetWindow(shell,3);
                while(before!=H.Zero&&!IsWindowVisible(before))before=GetWindow(before,3);
                placed=before==note||(before!=H.Zero&&SetWindowPos(note,before,0,0,0,0,0x13));
                if(!placed)Pump(25);
            }
            if(!placed)throw new Exception("Cannot position test note above desktop");
            Rectangle r;GetWindowRect(note,out r);
            int w=r.Width-r.X,h=r.Height-r.Y;
            Point saved=Cursor.Position;
            Point origin=new Point(r.X+w/2,r.Y+32);
            try{
            if(pointer){
                Pump(550);
                saved=Cursor.Position;
                Cursor.Position=origin;
                PostMessage(note,0xA1,2,Pack(origin));
            }
            H proxy=H.Zero;
            var timer=Stopwatch.StartNew();
            while(timer.ElapsedMilliseconds<2200 && proxy==H.Zero){
                Pump(10);
                for(H child=GetWindow(note,3);child!=H.Zero;child=GetWindow(child,3)){
                    if(GetWindow(child,4)==note && IsWindowVisible(child)){
                        Rectangle b;GetWindowRect(child,out b);
                        if(b.Width-b.X>=1400){proxy=child;break;}
                    }
                }
            }
            if(proxy==H.Zero)throw new Exception("No visible drag proxy");
            preview.Show();
            Rectangle bounds;GetWindowRect(shell,out bounds);
            Rectangle frame;GetWindowRect(proxy,out frame);
            H thumb;Marshal.ThrowExceptionForHR(DwmRegisterThumbnail(preview.Handle,proxy,out thumb));
            var props=new Props{flags=15,dest=new Rectangle(0,0,1400,height),
                src=new Rectangle(-frame.X,-frame.Y,1400-frame.X,height-frame.Y),opacity=255,visible=1};
            Marshal.ThrowExceptionForHR(DwmUpdateThumbnailProperties(thumb,ref props));
            int count=0,bad=0,min=1400,max=0;
            try{
                using(var reference=new Bitmap(bounds.Width-bounds.X,bounds.Height-bounds.Y))
                using(var image=Graphics.FromImage(reference))
                using(var b=new Bitmap(1400,height))
                using(var g=Graphics.FromImage(b))
                using(var log=new System.IO.StreamWriter(System.IO.Path.Combine(dir,"frames.csv"))){
                    H dc=image.GetHdc();
                    bool printed=PrintWindow(shell,dc,2);
                    image.ReleaseHdc(dc);
                    if(!printed)throw new Exception("Cannot read desktop reference");
                    log.WriteLine("ms,x,y,match,total,black,gray");
                    timer.Restart();
                    while(timer.ElapsedMilliseconds<3650 && IsWindowVisible(proxy)){
                        if(pointer){
                            long t=timer.ElapsedMilliseconds;
                            // Two direction reversals, with the button held still for 600 ms.
                            double phase=Math.Min(t,1350)+Math.Max(0,t-1950);
                            var point=new Point(origin.X+300-(int)(280*Math.Cos(phase*.003)),
                                origin.Y+90+(int)(75*Math.Sin(phase*.004)));
                            Cursor.Position=point;
                            PostMessage(note,0x200,1,Pack(new Point(point.X-r.X,point.Y-r.Y)));
                        }
                        Pump(18);
                        g.CopyFromScreen(0,0,0,0,b.Size);
                        int x0=1400,y0=height,x1=0,y1=0;
                        for(int y=0;y<height;y+=8)for(int x=0;x<1400;x+=8){
                            if(Delta(b.GetPixel(x,y),Color.Magenta)<10)continue;
                            x0=Math.Min(x,x0);x1=Math.Max(x,x1);
                            y0=Math.Min(y,y0);y1=Math.Max(y,y1);
                        }
                        if(Math.Abs(x1-x0-w)>65||Math.Abs(y1-y0-h)>65){
                            if(count==0)Console.WriteLine("bounds "+x0+","+y0+" "+x1+","+y1);
                            continue;
                        }
                        int match=0,total=0,black=0,gray=0;
                        for(int y=y0+h*6/10;y<y0+h*83/100;y+=14)
                        for(int x=x0+w/8;x<x0+w*7/8;x+=16){
                            Color c=b.GetPixel(x,y),target=reference.GetPixel(x-bounds.X,y-bounds.Y);
                            if(Delta(c,target)<42)match++;
                            if(Delta(c,Color.Black)<20)black++;
                            if(Delta(c,Color.FromArgb(223,230,238))<5)gray++;
                            total++;
                        }
                        min=Math.Min(min,x0);max=Math.Max(max,x0);
                        log.WriteLine("{0},{1},{2},{3},{4},{5},{6}",timer.ElapsedMilliseconds,x0,y0,match,total,black,gray);
                        count++;
                        if(match*10<total*7||(black+gray)*8>total)bad++;
                    }
                }
            }finally{DwmUnregisterThumbnail(thumb);}
            if(pointer){
                PostMessage(note,0x202,0,0);Pump(180);
                Rectangle final;GetWindowRect(note,out final);
                if(final.X==r.X||IsWindowVisible(proxy))throw new Exception("Release did not complete");
            }
            preview.Hide();mask.Hide();
            Console.WriteLine("Proxy frames="+count+" failed="+bad+" travel="+(max-min));
            if(count<30||bad!=0||max-min<180)
                throw new Exception("Drag proxy failed");
            }finally{
                if(pointer){
                    PostMessage(note,0x1f,0,0);
                    Cursor.Position=saved;
                    Console.WriteLine("Pointer restored="+(Cursor.Position==saved));
                }
            }
            if(!p.WaitForExit(6000)||p.ExitCode!=0)throw new Exception("Bench failed");
        }
    }
}
