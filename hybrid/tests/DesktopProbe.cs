using System;
using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Threading;
using H=System.IntPtr;
public static class DesktopProbe {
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
    static int Delta(Color a,Color b){
        return Math.Max(Math.Abs(a.R-b.R),Math.Max(Math.Abs(a.G-b.G),Math.Abs(a.B-b.B)));
    }
    static void Pump(int ms){var t=Stopwatch.StartNew();do{Application.DoEvents();Thread.Sleep(10);}while(t.ElapsedMilliseconds<ms);}
    public static void Run(string exe,string dir,bool extended){
        SetProcessDpiAwarenessContext((H)(-4));
        H shell=H.Zero;
        while((shell=FindWindowEx(H.Zero,shell,"WorkerW",null))!=H.Zero)
            if(IsWindowVisible(shell)&&FindWindowEx(shell,H.Zero,"SHELLDLL_DefView",null)!=H.Zero)break;
        if(shell==H.Zero)shell=FindWindowEx(H.Zero,H.Zero,"Progman",null);
        if(shell==H.Zero)throw new Exception("Missing desktop");
        using(var preview=new Form{StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(30,30,800,800),BackColor=Color.Magenta,FormBorderStyle=FormBorderStyle.None,TopMost=true})
        using(var p=Process.Start(new ProcessStartInfo(exe,"--bench-drag desktop.csv "+(extended?46:11)){WorkingDirectory=dir,UseShellExecute=false})){
            preview.Show();Pump(1050);p.Refresh();
            H note=p.MainWindowHandle;
            if(note==H.Zero||p.MainWindowTitle!="GlassNote Hybrid")throw new Exception("Missing note");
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
            H thumb;Marshal.ThrowExceptionForHR(DwmRegisterThumbnail(preview.Handle,note,out thumb));
            var props=new Props{flags=13,dest=new Rectangle(0,0,w,h),opacity=255,visible=1};
            Marshal.ThrowExceptionForHR(DwmUpdateThumbnailProperties(thumb,ref props));
            int checks=0,bad=0;
            Rectangle bounds;GetWindowRect(shell,out bounds);
            try{
                using(var reference=new Bitmap(bounds.Width-bounds.X,bounds.Height-bounds.Y))
                using(var image=Graphics.FromImage(reference)){
                    H dc=image.GetHdc();
                    bool printed=PrintWindow(shell,dc,2);
                    image.ReleaseHdc(dc);
                    if(!printed)throw new Exception("Cannot read desktop reference");
                    for(int i=0;i<(extended?84:18);i++){
                        if(i==18){
                            var work=Screen.PrimaryScreen.WorkingArea;
                            if(!SetWindowPos(note,H.Zero,work.Right-w-120,work.Top+120,0,0,0x15))
                                throw new Exception("Cannot reposition test note");
                        }
                        Pump(480);
                        GetWindowRect(note,out r);
                        // During the drag the root is detached; only check the final HWND.
                        if(i<18&&r.X<450)continue;
                        using(var b=new Bitmap(w,h))using(var g=Graphics.FromImage(b)){
                            g.CopyFromScreen(30,30,0,0,b.Size);
                            int match=0,neutral=0,total=0,distinct=0;
                            for(int y=h*6/10;y<h*85/100;y+=21)
                            for(int x=w/5;x<w*4/5;x+=29){
                                Color seen=b.GetPixel(x,y);
                                Color expected=reference.GetPixel(r.X+x-bounds.X,r.Y+y-bounds.Y);
                                Color fallback=Color.FromArgb(223,230,238);
                                if(Delta(expected,fallback)>40)distinct++;
                                if(Delta(seen,fallback)<4)neutral++;
                                if(Delta(seen,expected)<=40)match++;
                                total++;
                            }
                            Console.WriteLine("post-release "+checks+" match="+match+"/"+total+" grey="+neutral);
                            if(distinct<total/4)throw new Exception("Desktop too similar to fallback for a conclusive test");
                            if(match*10<total*7||neutral*10>total*8)bad++;
                            checks++;
                        }
                    }
                }
            }finally{DwmUnregisterThumbnail(thumb);}
            if(!p.WaitForExit(5000)||p.ExitCode!=0||checks<(extended?68:5)||bad!=0)
                throw new Exception("Desktop handoff failed: "+bad+" bad frames of "+checks);
        }
    }
}
