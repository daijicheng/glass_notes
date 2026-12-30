param([Parameter(Mandatory=$true)][string]$Exe,[string]$ReportDir)
$ErrorActionPreference='Stop'
if(!$ReportDir){$ReportDir=Join-Path $env:TEMP ("GlassDetail-"+[guid]::NewGuid())}
$dir=(New-Item -Type Directory -Path $ReportDir).FullName
Add-Type -ReferencedAssemblies System.Drawing,System.Windows.Forms @'
using System;
using System.IO;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using System.Runtime.InteropServices;
using H=System.IntPtr;

public class DetailProbe {
    [DllImport("user32")]static extern bool SetProcessDpiAwarenessContext(H c);
    [DllImport("user32")]static extern bool SetWindowPos(H h,H after,int x,int y,int w,int height,int flags);
    [DllImport("user32")]static extern bool PostMessage(H h,int msg,int w,int l);
    [DllImport("user32")]static extern bool GetWindowRect(H h,out Rectangle r);
    [DllImport("user32")]static extern uint GetDpiForWindow(H h);
    [DllImport("user32")]static extern H WindowFromPoint(Point pt);
    static void Pump(H h,int ms){
        var sw=Stopwatch.StartNew();
        while(sw.ElapsedMilliseconds<ms){

            Application.DoEvents();Thread.Sleep(12);
        }
    }
    public static void Run(string exe,string dir){
        SetProcessDpiAwarenessContext((H)(-4));
        using(var f=new Form{StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(0,0,1200,950),FormBorderStyle=FormBorderStyle.None}){
            // A fixed 9x3 timeline on 15-pixel pitch, fine rules and near-white swatches.
            f.Paint+=(o,e)=>{
                e.Graphics.Clear(Color.FromArgb(253,255,255));
                using(var tick=new SolidBrush(Color.FromArgb(208,211,211)))
                using(var rule=new SolidBrush(Color.FromArgb(220,220,220))){
                    for(int y=330;y<815;y+=15)e.Graphics.FillRectangle(tick,496,y,9,3);
                    e.Graphics.FillRectangle(rule,535,330,1,485);
                }
                for(int i=0;i<4;i++){
                    int v=195+i*16;
                    using(var brush=new SolidBrush(Color.FromArgb(v,v,v)))e.Graphics.FillRectangle(brush,555+25*i,530,25,100);
                }
            };
            f.Show();f.Refresh();Pump(H.Zero,350);
            using(var b=new Bitmap(200,120))
            using(var g=Graphics.FromImage(b)){
                int original=0,failures=0;

                g.CopyFromScreen(480,510,0,0,b.Size);
                original=b.GetPixel(20,8).G-b.GetPixel(20,1).G;
                if(Math.Abs(original-44)>4)throw new Exception("Reference pattern obstructed");
                b.Save(Path.Combine(dir,"reference.png"),System.Drawing.Imaging.ImageFormat.Png);
                using(var p=Process.Start(new ProcessStartInfo(exe,"--bench detail.csv 8"){UseShellExecute=false,WorkingDirectory=dir})){
                    Pump(H.Zero,850);p.Refresh();H note=p.MainWindowHandle;
                    if(note==H.Zero||p.MainWindowTitle!="GlassNote Hybrid")throw new Exception("Missing note");
                    for(int i=0;i<3;i++){
                        SetWindowPos(note,(H)(-1),330-45*i,50,508,824,0x10);
                        SetWindowPos(f.Handle,note,0,0,0,0,0x13);
                        Pump(H.Zero,600);
                        if(WindowFromPoint(new Point(500,550))!=note)throw new Exception("Occluded note");
                        g.CopyFromScreen(480,510,0,0,b.Size);
                        b.Save(Path.Combine(dir,"glass"+i+".png"),System.Drawing.Imaging.ImageFormat.Png);
                        int contrast=0;
                        for(int k=0;k<8;k++)contrast+=b.GetPixel(20,k*15+8).G-b.GetPixel(20,k*15+1).G;
                        int rule=b.GetPixel(65,60).G-b.GetPixel(55,60).G;
                        int last=0;
                        for(int k=0;k<4;k++){
                            int v=b.GetPixel(87+25*k,60).G;
                            if(v-last<10||Math.Abs(v-(195+16*k))>10)failures++;
                            last=v;
                        }
                        Console.WriteLine("sample="+i+" reference="+original+" contrast="+contrast/8+" rule="+rule);
                        if(contrast/8<14||rule<4)failures++;
                    }
                    Pump(H.Zero,5500);
                    if(!p.WaitForExit(3000)||p.ExitCode!=0||failures>0)throw new Exception("Lost light details: "+failures);
                }
            }
        }
    }
}
'@
[DetailProbe]::Run((Resolve-Path $Exe).Path,$dir)
