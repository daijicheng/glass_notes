param([Parameter(Mandatory=$true)][string]$Exe,[switch]$Partial)
# Run on an unlocked Windows desktop. A separate process is needed for WGC.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class ProbeWindow {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(long xy);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
}
'@
$null=[ProbeWindow]::SetProcessDpiAwarenessContext([IntPtr](-4))
$fixture=New-Object System.Windows.Forms.Form
$fixture.FormBorderStyle='None'
$fixture.StartPosition='Manual'
$fixture.Bounds=New-Object Drawing.Rectangle(10,10,1000,900)
if($Partial){$fixture.Left=180}
$fixture.BackColor=[Drawing.Color]::Black
$fixture.Show()
$fixture.Activate()
$fixture.Refresh()
$log=Join-Path $env:TEMP ("glass-motion-"+[guid]::NewGuid()+".csv")
$process=Start-Process -FilePath $Exe -ArgumentList '--bench',('"' + $log + '"'),'12' -PassThru -WindowStyle Hidden
$timer=[Diagnostics.Stopwatch]::StartNew()
$values=@()
$bitmap=New-Object Drawing.Bitmap(1,1)
$graphics=[Drawing.Graphics]::FromImage($bitmap)
$textBitmap=New-Object Drawing.Bitmap(245,65)
$textGraphics=[Drawing.Graphics]::FromImage($textBitmap)
try {
    for($step=1;$step -le 9;$step++){
        $fixture.BackColor=if($step%2){[Drawing.Color]::Black}else{[Drawing.Color]::White}
        $fixture.Refresh()
        while($timer.Elapsed.TotalSeconds -lt ($step+1)){
            [System.Windows.Forms.Application]::DoEvents()
            Start-Sleep -Milliseconds 20
        }
        [uint32]$owner=0
        $point=[long]300+([long]330 -shl 32)
        $null=[ProbeWindow]::GetWindowThreadProcessId([ProbeWindow]::WindowFromPoint($point),[ref]$owner)
        if($owner -ne $process.Id){throw 'Test note is obstructed'}
        $graphics.CopyFromScreen(300,330,0,0,$bitmap.Size)
        $values+=$bitmap.GetPixel(0,0).R
        if($step -eq 4 -and !$Partial) {
            $textGraphics.CopyFromScreen(123,169,0,0,$textBitmap.Size)
            $ink=0
            for($y=0;$y -lt 65;$y++){
                for($x=0;$x -lt 245;$x++){
                    if($textBitmap.GetPixel($x,$y).R -lt 120){$ink++}
                }
            }
            "Text pixels $ink"
            if($ink -lt 60){throw 'No visible text on white background'}
        }
    }
    if(!$process.WaitForExit(6000) -or $process.ExitCode -ne 0){throw "Application test failed, log $log, intensity $values"}
    $rows=Import-Csv $log
    "Intensity $values"
    "Log $log"
    if([int]$rows[-1].wgc -lt 5){throw 'No sustained WGC stream'}
    for($i=0;$i -lt $values.Count;$i++){
        if(($i%2 -and $values[$i] -lt 170) -or (!($i%2) -and $values[$i] -gt 80)){throw 'Background mismatch'}
    }
} finally {
    $graphics.Dispose()
    $textGraphics.Dispose()
    $textBitmap.Dispose()
    $bitmap.Dispose()
    $fixture.Close()
    $fixture.Dispose()
}
