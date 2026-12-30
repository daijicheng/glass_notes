param([Parameter(Mandatory=$true)][string]$Exe,[string]$ReportDir,[ValidateRange(1,10)][int]$Rounds=1,[switch]$RealApps,[string]$ClionPath)
$ErrorActionPreference='Stop'
$Exe=(Resolve-Path -LiteralPath $Exe).Path
if(!$ReportDir){$ReportDir=Join-Path $env:TEMP ("GlassNote-gate-"+[guid]::NewGuid())}
$null=New-Item -ItemType Directory -Path $ReportDir
$ReportDir=(Resolve-Path -LiteralPath $ReportDir).Path
$ps="$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe"
$hash=(Get-FileHash -LiteralPath $Exe).Hash
Write-Host "Release checks for $hash in $ReportDir"
function Invoke-GlassCheck([string]$name,[string]$script,[string[]]$options){
    & $ps -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\$script" -Exe $Exe @options *> "$ReportDir\$name.log"
    $exitCode=$LASTEXITCODE
    [IO.File]::ReadAllText("$ReportDir\$name.log")
    if($exitCode -ne 0){throw "$name failed, inspect $ReportDir\$name.log"}
}
function Invoke-GlassBenchmark([string]$mode,[int]$seconds,[string]$name){
    $p=Start-Process -FilePath $Exe -WorkingDirectory $ReportDir -ArgumentList $mode,"$name.csv",$seconds -WindowStyle Hidden -PassThru
    if(!$p.WaitForExit(($seconds+10)*1000) -or $p.ExitCode -ne 0){throw "$name failed or timed out"}
    $rows=@(Import-Csv "$ReportDir\$name.csv")
    if($rows.Count -ne $seconds){throw "Incomplete $name benchmark"}
    return $rows
}
$status='FAILED'
try{
    foreach($round in 1..$Rounds){
        Invoke-GlassCheck "interaction-$round" 'test-interaction.ps1' @('-Output',"$ReportDir\interaction-$round")
    }
    Invoke-GlassCheck 'detail' 'test-detail.ps1' @('-ReportDir',"$ReportDir\detail")
    Invoke-GlassCheck 'toolbar' 'test-toolbar.ps1' @('-ReportDir',"$ReportDir\toolbar")
    Invoke-GlassCheck 'proxy' 'test-proxy.ps1' @('-ReportDir',"$ReportDir\proxy")
    Invoke-GlassCheck 'desktop' 'test-desktop.ps1' @('-ReportDir',"$ReportDir\desktop")
    if($RealApps){
        foreach($app in 'Explorer','Edge','Code'){
            Invoke-GlassCheck $app 'test-real-apps.ps1' @('-App',$app,'-ReportDir',"$ReportDir\$app",'-Fast')
        }
        if($ClionPath){
            Invoke-GlassCheck 'CLion' 'test-real-apps.ps1' @('-App','CLion','-ClionPath',$ClionPath,'-ReportDir',"$ReportDir\CLion")
        }
    }
    Invoke-GlassCheck 'live' 'test-drag-live.ps1' @('-Log',"$ReportDir\live.csv")
    Invoke-GlassCheck 'ink' 'test-drag-live.ps1' @('-Ink','-Log',"$ReportDir\ink.csv")
    Invoke-GlassCheck 'storage' 'test-storage.ps1' @()
    Invoke-GlassCheck 'editing' 'test-edit.ps1' @()
    $multi=Invoke-GlassBenchmark '--bench-multi' 10 'multi'
    if([int]$multi[-1].windows -lt 2 -or [int]$multi[-1].layerDraws -lt 1){throw 'Missing note overlap'}
    $single=Invoke-GlassBenchmark '--bench-drag' 42 'drag'
    $settled=@($single|Where-Object {[int]$_.second -ge 37})
    if($settled.Count -ne 6 -or ($settled|Measure-Object workingSet -Maximum).Maximum -ge 100MB){throw 'Working set above 100 MiB after drag'}
    if((Get-FileHash -LiteralPath $Exe).Hash -ne $hash){throw 'Candidate changed during checks'}
    $status='PASS'
}finally{
    [pscustomobject]@{result=$status;sha256=$hash;rounds=$Rounds;timestamp=[DateTime]::UtcNow.ToString('o')} |
        ConvertTo-Json | Set-Content -Encoding UTF8 "$ReportDir\result.json"
    Write-Host "$status - $ReportDir"
}
