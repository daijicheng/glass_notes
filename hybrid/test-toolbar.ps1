param([Parameter(Mandatory=$true)][string]$Exe,[string]$ReportDir,[switch]$Drag)
$ErrorActionPreference='Stop'
if(!$ReportDir){$ReportDir=Join-Path $env:TEMP ("GlassBar-"+[guid]::NewGuid())}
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

public class BarProbe {
    [DllImport("user32")]static extern bool SetProcessDpiAwarenessContext(H c);
    [DllImport("user32")]static extern bool SetWindowPos(H h,H after,int x,int y,int w,int height,int flags);
    [DllImport("user32")]static extern bool PostMessage(H h,int msg,int w,int l);
    [DllImport("user32")]static extern bool GetWindowRect(H h,out Rectangle r);
    [DllImport("user32")]static extern uint GetDpiForWindow(H h);
    [DllImport("user32")]static extern H WindowFromPoint(Point pt);
    static void Pump(H h,int ms){
        var sw=Stopwatch.StartNew();
        while(sw.ElapsedMilliseconds<ms){
            if(h!=H.Zero)PostMessage(h,0x200,0,100|(110<<16));
            Application.DoEvents();Thread.Sleep(12);
        }
    }
    public static void Run(string exe,string dir,bool drag){
        SetProcessDpiAwarenessContext((H)(-4));
        using(var f=new Form{StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(0,0,1100,960),FormBorderStyle=FormBorderStyle.None}){
            int phase=0;
            f.Paint+=(o,e)=>{
                e.Graphics.Clear(phase==0?Color.FromArgb(21,67,131):Color.FromArgb(245,241,235));
                for(int x=-200;x<1200;x+=120)
                    e.Graphics.FillPolygon(phase==0?Brushes.DeepSkyBlue:Brushes.LightCoral,new[]{new Point(x,0),new Point(x+51,0),new Point(x+285,960),new Point(x+234,960)});
            };
            f.Show();f.Refresh();
            using(var p=Process.Start(new ProcessStartInfo(exe,drag?"--bench-drag bar.csv 8":"--bench bar.csv 8"){UseShellExecute=false,WorkingDirectory=dir})){
                Pump(H.Zero,1000);p.Refresh();H note=p.MainWindowHandle;
                if(note==H.Zero||p.MainWindowTitle!="GlassNote Hybrid")throw new Exception("Missing note");
                SetWindowPos(note,(H)(-1),0,0,0,0,3);
                SetWindowPos(f.Handle,note,0,0,0,0,0x13);
                Rectangle r;GetWindowRect(note,out r);
                int width=r.Width-r.X;
                double dpi=GetDpiForWindow(note)/96.0;
                int height=(int)Math.Round(68*dpi);
                long previous=0;
                for(phase=0;phase<(drag?1:2);phase++){
                    f.Refresh();Pump(note,drag?500:950);
                    if(WindowFromPoint(new Point(r.X+width/2,r.Height-height/2))!=note)throw new Exception("Occluded note");
                    using(var b=new Bitmap(width,height))
                    using(var g=Graphics.FromImage(b)){
                        g.CopyFromScreen(r.X,r.Height-height,0,0,b.Size);
                        b.Save(Path.Combine(dir,"bar"+phase+".png"),System.Drawing.Imaging.ImageFormat.Png);
                        long sum=0;int count=0,rim=0;
                        for(int x=(int)(width/2-102*dpi);x<width/2+102*dpi;x++){
                            int body=b.GetPixel(x,(int)(15*dpi)).R;
                            sum+=body;count++;
                            int high=0;
                            for(int y=(int)(7*dpi);y<11*dpi;y++)high=Math.Max(high,b.GetPixel(x,y).R);
                            if(high>body+25)rim++;
                        }
                        if(!drag&&phase==0&&rim<count/3)throw new Exception("Missing secondary lens rim");
                        Console.WriteLine("Rim pixels "+rim+"/"+count);
                        long mean=sum/count;Console.WriteLine("Strip "+phase+" red="+mean);
                        if(phase==1&&Math.Abs(mean-previous)<70)throw new Exception("Toolbar failed to transmit changing background");
                        previous=mean;
                    }
                }
                Pump(note,drag?6600:5300);
                if(!p.WaitForExit(3000)||p.ExitCode!=0)throw new Exception("Bench failed");
            }
        }
    }
}
'@
[BarProbe]::Run((Resolve-Path $Exe).Path,$dir,$Drag.IsPresent)
if($Drag){
    $rows=@(Import-Csv "$dir\bar.csv")
    if($rows.Count -ne 8 -or [int]$rows[-1].dragFrames -lt 100){throw 'Insufficient toolbar drag commits'}
    Write-Host "Toolbar drag commits $($rows[-1].dragFrames)"
}
