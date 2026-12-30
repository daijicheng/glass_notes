param([Parameter(Mandatory=$true)][string]$Exe,[switch]$Ink,[string]$Log)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class DragProbe {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
}
'@
$null=[DragProbe]::SetProcessDpiAwarenessContext([intptr](-4))
$scale=[DragProbe]::GetDpiForSystem()/96.0
$probeX=400+[int](178*$scale)
$probeY=260+[int](158*$scale)
if($probeX -gt 1150 -or $probeY -gt 780){throw 'BLOCKED: probe outside fixture'}
$form=New-Object Windows.Forms.Form
$form.FormBorderStyle='None'
$form.StartPosition='Manual'
$form.Bounds=New-Object Drawing.Rectangle(10,10,1300,900)
$form.BackColor=[Drawing.Color]::Black
$form.Show()
$form.Activate()
$form.Refresh()
if(!$Log){$Log=Join-Path $env:TEMP ("glass-drag-"+[guid]::NewGuid()+".csv")}
$process=Start-Process -FilePath $Exe -ArgumentList '--bench-drag',('"'+$log+'"'),'8' -PassThru -WindowStyle Hidden
$timer=[Diagnostics.Stopwatch]::StartNew()
function Wait-Until([int]$ms){
    while($timer.ElapsedMilliseconds -lt $ms){
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 5
    }
}
$bitmap=New-Object Drawing.Bitmap(1,1)
$graphics=[Drawing.Graphics]::FromImage($bitmap)
try{
    Wait-Until 2550
    if($Ink){
        # Find the moving Lens interior on the black fixture from its 11/255
        # tint. Count bright title pixels, omitting the rim and top handle.
        $frame=New-Object Drawing.Bitmap(1200,820)
        $g=[Drawing.Graphics]::FromImage($frame)
        try{
            foreach($ms in 3000,3900,4800,5600){
                Wait-Until $ms
                $g.CopyFromScreen(20,20,0,0,$frame.Size)
                $x=0;$y=0
                while($x -lt 650 -and $frame.GetPixel($x,$probeY-20).R -ne 11){$x++}
                while($y -lt 410 -and $frame.GetPixel($probeX-20,$y).R -ne 11){$y++}
                if($x -ge 650 -or $y -ge 410){throw "Missing proxy at $ms"}
                $count=0
                for($i=$x+[int](15*$scale);$i -lt [math]::Min($frame.Width,$x+188*$scale);$i++){
                    for($j=$y+[int](20*$scale);$j -lt $y+53*$scale;$j++){
                        if($frame.GetPixel($i,$j).R -gt 160){$count++}
                    }
                }
                "At $ms ms, title ink $count"
                if($count -lt 300){throw 'Missing foreground'}
            }
        }finally{$g.Dispose();$frame.Dispose()}
        if(!$process.WaitForExit(5000) -or $process.ExitCode){throw 'Replay error'}
        return
    }
    # All replay positions cover the same interior probe.
    $red=foreach($i in 0..9){
        $form.BackColor=if($i%2){[Drawing.Color]::Black}else{[Drawing.Color]::White}
        $form.Refresh()
        Wait-Until (2850+320*$i)
        $graphics.CopyFromScreen($probeX,$probeY,0,0,$bitmap.Size)
        $bitmap.GetPixel(0,0).R
        Wait-Until (2870+320*$i)
    }
    if(!$process.WaitForExit(6000) -or $process.ExitCode){throw 'Replay failed'}
    $rows=Import-Csv $log
    $count=0
    for($i=0;$i -lt $red.Length;$i++){
        if(($i%2 -eq 0 -and $red[$i] -gt 220) -or ($i%2 -eq 1 -and $red[$i] -ge 5 -and $red[$i] -lt 45)){$count++}
    }
    "Samples $red. Matches $count/10. Commits $($rows[-1].dragFrames). Log $log"
    if($count -ne 10 -or [int]$rows[4].wgc -le [int]$rows[2].wgc){throw 'No live background during drag'}
}finally{
    $graphics.Dispose();$bitmap.Dispose();$form.Close();$form.Dispose()
}
