param([string]$Exe,[string]$Output,[switch]$Original,[switch]$Demo,[switch]$Hover)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class FrameProbe {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(long xy);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd,out RECT box);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h,int msg,IntPtr w,IntPtr l);
    public struct RECT {public int l,t,r,b;}
}
'@
$null=[FrameProbe]::SetProcessDpiAwarenessContext([intptr](-4))
$form=New-Object Windows.Forms.Form
$form.FormBorderStyle='None'
$form.StartPosition='Manual'
$form.Bounds=New-Object Drawing.Rectangle(10,10,1000,1000)
$form.BackColor=[Drawing.Color]::White
$form.Show()
$form.Activate()
$form.Refresh()
$path=Join-Path $env:TEMP ("Visual-"+[guid]::NewGuid())
$null=New-Item -Type Directory "$path\GlassNoteHybridData"
$arguments='--bench test.csv 8'
if($Original){$arguments='--memory single'}
if($Demo){
    Copy-Item $Exe "$path\GlassNote.Hybrid.exe"
    $Exe="$path\GlassNote.Hybrid.exe"
    $arguments='--isolated'
    if(Test-Path "$Output\fixture.json"){
        Copy-Item "$Output\fixture.json" "$path\legacy.json"
        Copy-Item "$Output\images" $path -Recurse
        $arguments='--isolated --import legacy.json'
    }
}
$p=Start-Process -FilePath $Exe -ArgumentList $arguments -WindowStyle Hidden -WorkingDirectory $path -PassThru
function Wait-Probe([int]$ms){
    $sw=[Diagnostics.Stopwatch]::StartNew()
    while($sw.ElapsedMilliseconds -lt $ms){[Windows.Forms.Application]::DoEvents();Start-Sleep -Milliseconds 15}
}
function Save-Probe([string]$suffix){
    $owner=[uint32]0
    $window=[FrameProbe]::WindowFromPoint([long]300+([long]330 -shl 32))
    $null=[FrameProbe]::GetWindowThreadProcessId($window,[ref]$owner)
    if($owner -ne $p.Id){throw 'Obstructed test'}
    $script:hwnd=$window
    $box=New-Object FrameProbe+RECT
    $null=[FrameProbe]::GetWindowRect($window,[ref]$box)
    if($box.l -lt 10 -or $box.t -lt 10 -or $box.r -gt 1010 -or $box.b -gt 1010){throw 'Test outside fixture'}
    $bmp=New-Object Drawing.Bitmap(($box.r-$box.l),($box.b-$box.t))
    $g=[Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($box.l,$box.t,0,0,$bmp.Size)
    $bmp.Save("$Output\$suffix.png",[Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose();$bmp.Dispose()
}
try{
    if($Original){Wait-Probe 4500}else{Wait-Probe 2800}
    Save-Probe 'white'
    $form.BackColor=[Drawing.Color]::Black;$form.Refresh()
    Wait-Probe 800
    Save-Probe 'black'
    $img=New-Object Drawing.Bitmap(1000,1000)
    $draw=[Drawing.Graphics]::FromImage($img)
    $draw.Clear([Drawing.Color]::White)
    for($i=0;$i -lt 1000;$i+=70){
        $draw.FillRectangle([Drawing.Brushes]::DeepSkyBlue,$i,0,30,1000)
        $draw.FillRectangle([Drawing.Brushes]::Tomato,0,$i,1000,14)
    }
    $form.BackgroundImage=$img;$form.Refresh()
    Wait-Probe 900
    Save-Probe 'grid'
    if($Demo){
        $form.BackgroundImage=$null;$form.BackColor=[Drawing.Color]::White;$form.Refresh()
        $null=[FrameProbe]::PostMessageW($hwnd,0x201,[intptr]1,[intptr](100+46*65536))
        Wait-Probe 550
        Save-Probe 'drawer'
        if(Test-Path "$Output\fixture.json"){
            $null=$p.CloseMainWindow()
            if(!$p.WaitForExit(4000)){throw 'Close timeout'}
            $p=Start-Process -FilePath $Exe -ArgumentList '--isolated' -WindowStyle Hidden -WorkingDirectory $path -PassThru
            Wait-Probe 1800
            Save-Probe 'reopened'
            $null=[FrameProbe]::PostMessageW($hwnd,0x201,[intptr]1,[intptr](180+210*65536))
            Wait-Probe 650
            $view=[FrameProbe]::WindowFromPoint([long]300+([long]330 -shl 32))
            $pidView=[uint32]0
            $null=[FrameProbe]::GetWindowThreadProcessId($view,[ref]$pidView)
            if($pidView -ne $p.Id -or $hwnd -eq $view){throw 'Image preview failed'}
            $null=[FrameProbe]::PostMessageW($view,0x100,[intptr]27,[intptr]1)
            Wait-Probe 450
            if([FrameProbe]::WindowFromPoint([long]300+([long]330 -shl 32)) -ne $hwnd){throw 'Preview did not close'}
            'PASS image preview and Escape'
        }
    }
    $draw.Dispose();$img.Dispose()
} finally {
    if($Demo -and !$p.HasExited){$null=$p.CloseMainWindow()}
    $form.Close();$form.Dispose()
    $p.WaitForExit(8000)
    $p.ExitCode
    $path
}
