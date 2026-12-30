param([Parameter(Mandatory=$true)][string]$Exe,[string]$ReportDir="$env:TEMP\GlassHint-$([guid]::NewGuid())")
$ErrorActionPreference='Stop'
$dir=(New-Item -ItemType Directory -Path $ReportDir).FullName
Add-Type -ReferencedAssemblies System.Drawing,System.Windows.Forms @'
using System;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using H=System.IntPtr;
public class HintTest {
 [DllImport("user32")]static extern bool SetProcessDpiAwarenessContext(H context);
 [DllImport("user32")]static extern bool GetWindowRect(H h,out Rectangle r);
 [DllImport("user32")]static extern int GetDpiForWindow(H h);
 [DllImport("user32")]static extern H WindowFromPoint(Point p);
 [DllImport("user32")]static extern bool SetWindowPos(H h,H z,int x,int y,int w,int height,int flags);
 static void Probe(H h,Point point,Rectangle area,string path,bool show){
    Cursor.Position=point;
    Thread.Sleep(680);
    if(WindowFromPoint(point)!=h)throw new Exception("Test window obscured");
    using(var b=new Bitmap(area.Width,area.Height)){
        using(var g=Graphics.FromImage(b))g.CopyFromScreen(area.Location,Point.Empty,b.Size);
        b.Save(path+".png",System.Drawing.Imaging.ImageFormat.Png);
        int pixels=0;
        for(int y=0;y<b.Height;y++)for(int x=0;x<b.Width;x++){
            var c=b.GetPixel(x,y);
            if(c.R>=14&&c.R<=30&&c.G>=21&&c.G<=37&&c.B>=35&&c.B<=52)pixels++;
        }
        Console.WriteLine(path+" dark pixels "+pixels);
        if((pixels>area.Height*16)!=show)throw new Exception("Unexpected tooltip visibility");
    }
 }
 public static void Run(string exe,string dir){
    SetProcessDpiAwarenessContext((H)(-4));
    Point old=Cursor.Position;
    using(var p=Process.Start(new ProcessStartInfo(exe,"--bench hint.csv 8"){UseShellExecute=false,WorkingDirectory=dir})){
        Thread.Sleep(1450);p.Refresh();
        var h=p.MainWindowHandle;
        if(h==H.Zero||p.MainWindowTitle!="GlassNote Hybrid")throw new Exception("No isolated note");
        SetWindowPos(h,(H)(-1),80,80,0,0,0x11);
        Thread.Sleep(250);
        Rectangle r;GetWindowRect(h,out r);
        double d=GetDpiForWindow(h)/96.0;
        int mid=(r.X+r.Width)/2;
        var top=new Rectangle(r.X+(int)(14*d),r.Y+(int)(51*d),(int)(180*d),(int)(30*d));
        var bottom=new Rectangle(mid-(int)(170*d),r.Height-(int)(91*d),(int)(225*d),(int)(30*d));
        try{
            Probe(h,new Point(r.X+(int)(35*d),r.Y+(int)(31*d)),top,dir+"/new",true);
            Probe(h,new Point(r.X+(int)(67*d),r.Y+(int)(31*d)),top,dir+"/manage",true);
            Probe(h,new Point(mid-(int)(112*d),r.Height-(int)(41*d)),bottom,dir+"/bold",true);
            Probe(h,new Point(mid,r.Y+(int)(150*d)),bottom,dir+"/leave",false);
        }finally{Cursor.Position=old;}
        if(!p.WaitForExit(10000)||p.ExitCode!=0)throw new Exception("Benchmark failed");
    }
 }
}
'@
[HintTest]::Run((Resolve-Path $Exe).Path,$dir)
