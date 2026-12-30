param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference='Stop'
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class TypeProbe{
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h,int m,IntPtr w,IntPtr l);
}
'@
$dir=Join-Path $env:TEMP ('Glass-edit-'+[guid]::NewGuid())
$null=New-Item -Type Directory $dir
$app="$dir\GlassNote.Hybrid.exe"
Copy-Item $Exe $app
[IO.File]::WriteAllText("$dir\fixture.json",'{"Notes":[{"Style":"Lens","Blocks":[{"Kind":"Paragraph","Text":""}]}]}')
$cases=@(
    @('[] alpha<cr>beta<cr><cr>tail','[ ] alpha<cr>[ ] beta<cr>tail'),
    @('- a<cr><bs>b','* a<cr>b'),
    @('# <cr>plain','plain'),
    @('# hello<cr>world','hello<cr>world'),
    @('[] <bs>abc','abc'),
    @('one<cr><bs>two','onetwo'),
    @('x y z','x y z')
)
function Expand-Keys($s){$s.Replace('<cr>',[string][char]13).Replace('<bs>',[string][char]8)}
foreach($test in $cases){
    $run=Join-Path $dir ([guid]::NewGuid().ToString())
    $null=New-Item -Type Directory "$run\GlassNoteHybridData"
    Copy-Item $app $run
    Copy-Item "$dir\fixture.json" $run
    $file="$run\GlassNoteHybridData\note-000000.json"
    $p=Start-Process "$run\GlassNote.Hybrid.exe" -WindowStyle Hidden -ArgumentList '--isolated --import fixture.json' -WorkingDirectory $run -PassThru
    try{
        for($i=0;$i -lt 50;$i++){
            $p.Refresh()
            if($p.MainWindowHandle -ne [intptr]::Zero){break}
            Start-Sleep -Milliseconds 100
        }
        if($p.MainWindowHandle -eq [intptr]::Zero){throw "Cannot start $run"}
        foreach($ch in (Expand-Keys $test[0]).ToCharArray()){
            if(![TypeProbe]::PostMessageW($p.MainWindowHandle,0x102,[intptr][int]$ch,[intptr]1)){throw 'Input failed'}
            Start-Sleep -Milliseconds 18
        }
        Start-Sleep -Milliseconds 400
    }finally{
        if(!$p.HasExited){$null=$p.CloseMainWindow()}
        if(!$p.WaitForExit(4000) -or $p.ExitCode){throw "Exit error $run"}
    }
    $saved=[IO.File]::ReadAllText($file)|ConvertFrom-Json
    $text=$saved.Text.Replace([string][char]0x2610,'[ ]').Replace([string][char]0x2022,'*').Replace([string][char]13,'<cr>')
    if($text -cne $test[1]){
        Write-Warning "$($test[0]) -> '$text' expected '$($test[1])' in $run"
        $failed=$true
    }else{"PASS $text"}
}
if($failed){throw "Editing mismatch in $dir"}
