param([Parameter(Mandatory=$true)][string]$Exe,[switch]$Tray)
$ErrorActionPreference='Stop'
$dir=Join-Path $env:TEMP ('GlassNote-actions-'+[Guid]::NewGuid())
$data="$dir\GlassNoteHybridData"
$null=New-Item -Type Directory $data
$app="$dir\GlassNote.Hybrid.exe"
Copy-Item -LiteralPath $Exe $app
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public class ActionProbe {
    delegate bool Callback(IntPtr h,IntPtr arg);
    [DllImport("user32.dll")]static extern bool EnumWindows(Callback cb,IntPtr arg);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr h,StringBuilder s,int len);
    [DllImport("user32.dll")]public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")]public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")]public static extern bool PostMessageW(IntPtr h,int msg,IntPtr w,IntPtr l);
    public static IntPtr Find(int process,string name){
        IntPtr result=IntPtr.Zero;
        EnumWindows(delegate(IntPtr w,IntPtr ignored){
            int pid;GetWindowThreadProcessId(w,out pid);
            if(pid!=process)return true;
            var buf=new StringBuilder(128);GetClassName(w,buf,128);
            if(buf.ToString()!=name)return true;
            result=w;return false;
        },IntPtr.Zero);
        return result;
    }
}
'@
$null=[ActionProbe]::SetProcessDpiAwarenessContext([intptr](-4))
function Send-Probe($handle,[int]$msg,[int]$w=0,[int]$l=0){
    if($handle -eq [intptr]::Zero -or ![ActionProbe]::PostMessageW($handle,$msg,[intptr]$w,[intptr]$l)){throw "Post failed $msg"}
    Start-Sleep -Milliseconds 260
}
function Click-Probe([int]$x,[int]$y){
    $scale=[ActionProbe]::GetDpiForWindow($window)/96.0
    $pos=[int]($x*$scale)+65536*[int]($y*$scale)
    Write-Host "Click $x $y at scale $scale on $window $pos"
    Send-Probe $window 0x201 1 $pos
    Send-Probe $window 0x202 0 $pos
}
function Wait-ProbeWindow([string]$class){
    for($i=0;$i -lt 50;$i++){
        $found=[ActionProbe]::Find($process.Id,$class)
        if($found -ne [intptr]::Zero){return $found}
        Start-Sleep -Milliseconds 100
    }
    throw "No $class in test process"
}
if($Tray){
    foreach($other in (Get-Process GlassNote.Hybrid -ErrorAction SilentlyContinue)){
        if([ActionProbe]::Find($other.Id,'GlassNote.Hybrid.V3.Shell') -ne [intptr]::Zero){throw 'Hybrid v3 already running'}
    }
    $process=Start-Process $app -WindowStyle Hidden -PassThru
}else{
    $process=Start-Process $app -WindowStyle Hidden -ArgumentList '--isolated' -PassThru
}
try{
    $window=Wait-ProbeWindow 'GlassNote.Hybrid'
    Start-Sleep -Milliseconds 1300
    if($Tray){
        $shell=Wait-ProbeWindow 'GlassNote.Hybrid.V3.Shell'
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $records=foreach($i in 1..40){
            $delay=1000*$i-$timer.ElapsedMilliseconds
            if($delay -gt 0){Start-Sleep -Milliseconds $delay}
            $process.Refresh()
            if($process.HasExited){throw 'Unexpected exit'}
            [pscustomobject]@{second=$i;ms=$timer.ElapsedMilliseconds;workingSet=$process.WorkingSet64;privateBytes=$process.PrivateMemorySize64;cpuMs=[int]$process.TotalProcessorTime.TotalMilliseconds}
        }
        $records|Export-Csv -NoTypeInformation "$dir\tray.csv"
        $records|Select-Object -Index 29,39
        Send-Probe $window 0x10
        if($process.HasExited){throw 'Tray did not stay alive'}
        $again=Start-Process $app -WindowStyle Hidden -PassThru
        if(!$again.WaitForExit(4000) -or $again.ExitCode){throw 'Second invocation failed'}
        $window=Wait-ProbeWindow 'GlassNote.Hybrid'
        Start-Sleep -Milliseconds 900
        'PASS tray and second invocation'
    }
    Click-Probe 36 98
    Click-Probe 257 31
    Click-Probe 90 475
    Click-Probe 225 31
    Click-Probe 289 31
    Send-Probe $window 0x10
    if(!$Tray -and (!$process.WaitForExit(5000) -or $process.ExitCode)){throw "Close failed, exit $($process.ExitCode)"}
    $saved=[IO.File]::ReadAllText("$data\note-000000.json")|ConvertFrom-Json
    if($saved.Style -ne 5 -or $saved.Placement[4] -ne 1 -or $saved.Placement[5] -ne 1){throw "Style $($saved.Style), placement $($saved.Placement)"}
    if(!$saved.Text.Contains([char]0x2610) -or $saved.Text.Contains([char]0x2611)){throw 'Todo toggle failed'}
    'PASS todo, material, pin, collapse and save'
    if(!$Tray){
        $saved.Deleted=$true
        $saved.Text='HiddenTarget'
        $recycle="$data\note-000001.json"
        [IO.File]::WriteAllText($recycle,($saved|ConvertTo-Json -Compress))
        $process=Start-Process $app -WindowStyle Hidden -ArgumentList '--isolated' -PassThru
        $window=Wait-ProbeWindow 'GlassNote.Hybrid'
        Start-Sleep -Milliseconds 900
        Click-Probe 303 31
        Click-Probe 67 31
        Click-Probe 317 77
        Send-Probe $window 0x102 81
        Click-Probe 301 142
        if(!([IO.File]::ReadAllText($recycle)|ConvertFrom-Json).Deleted){throw 'Search did not filter'}
        Send-Probe $window 0x102 8
        Click-Probe 301 142
        if(([IO.File]::ReadAllText($recycle)|ConvertFrom-Json).Deleted){throw 'Restore failed'}
        'PASS reopen, expand, search, recycle and restore'
    }
}finally{
    if(!$process.HasExited){
        if($Tray -and $shell){
            Send-Probe $shell 0x8047
            $window=Wait-ProbeWindow 'GlassNote.Hybrid'
            Start-Sleep -Milliseconds 650
            Send-Probe $shell 0x312 2
            Start-Sleep -Milliseconds 550
            Send-Probe $window 0x201 1 ([int](309*[ActionProbe]::GetDpiForWindow($window)/96)+65536*[int](533*[ActionProbe]::GetDpiForWindow($window)/96))
        }else{$null=$process.CloseMainWindow()}
        if(!$process.WaitForExit(5000)){throw 'Test process did not exit'}
    }
    $dir
}
