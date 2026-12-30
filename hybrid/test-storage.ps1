param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference='Stop'
$folder=Join-Path $env:TEMP ("GlassNote-edit-"+[guid]::NewGuid())
$data=Join-Path $folder 'GlassNoteHybridData'
$null=New-Item -ItemType Directory -Path $data -Force
$file=Join-Path $data 'note-000000.json'
$app=Join-Path $folder 'GlassNote.Hybrid.exe'
Copy-Item -LiteralPath $Exe -Destination $app
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class Messages {
    [DllImport("user32.dll",EntryPoint="PostMessageW")]public static extern bool Post(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp);
}
'@
foreach($run in 1,2){
    $process=Start-Process -FilePath $app -ArgumentList '--isolated' -WindowStyle Hidden -PassThru
    try {
        for($i=0;$i -lt 50 -and !$process.HasExited;$i++){
            Start-Sleep -Milliseconds 100
            $process.Refresh()
            if($process.MainWindowHandle -ne 0){break}
        }
        $window=$process.MainWindowHandle
        if(!$window -or $process.MainWindowTitle -ne 'GlassNote Hybrid'){throw 'Preview unavailable or already open'}
        if($run -eq 1){
            foreach($key in 'StageTest'.ToCharArray()){
                if(![Messages]::Post($window,0x102,[IntPtr]([int]$key),[IntPtr]1)){throw 'Input failed'}
            }
            Start-Sleep -Milliseconds 1500
            if(!(Test-Path $file)){throw 'Autosave missing'}
        }
    }finally{
        if(!$process.HasExited -and $process.MainWindowTitle -eq 'GlassNote Hybrid'){
            $null=$process.CloseMainWindow()
            if(!$process.WaitForExit(4000)){throw 'Test did not close'}
        }
    }
    if($process.ExitCode -ne 0){throw 'Abnormal exit'}
    $saved=[IO.File]::ReadAllText($file)|ConvertFrom-Json
    $rtf=[Text.Encoding]::ASCII.GetString([Convert]::FromBase64String($saved.Rtf))
    if(!$rtf.Contains('StageTest')){throw 'Text missing'}
    "Pass $run - RTF stored, style $($saved.Style), bounds $($saved.Placement)"
}
