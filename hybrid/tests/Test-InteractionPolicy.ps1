# Offline replay of recorded evidence, including negative controls.
$ErrorActionPreference='Stop'
$assertion=Join-Path $PSScriptRoot 'Assert-Interaction.ps1'
$root=Join-Path $PSScriptRoot '..\results\v3.1'
$dir=Join-Path $env:TEMP ('GlassNote-policy-'+[guid]::NewGuid())
$null=New-Item -Type Directory $dir
function Confirm-Rejection([string]$folder,[string]$reason){
    try{& $assertion -Directory $folder}
    catch{
        if($_.Exception.Message -notlike $reason){throw}
        "PASS rejected $reason"
        return
    }
    throw "Unexpectedly accepted $reason"
}
& $assertion -Directory "$root\after"
Confirm-Rejection "$root\before" 'Capture churn*'
Copy-Item "$root\after\*.csv" $dir
foreach($step in 'raised-no-ghost','tooltip-gone','after-drag','closed-no-ghost'){
    $checks=Import-Csv "$root\after\interaction.csv"
    ($checks|Where-Object {$_.step -eq $step}).result='FAIL'
    $checks|Export-Csv -NoTypeInformation "$dir\interaction.csv"
    Confirm-Rejection $dir "Missing or failed step $step"
}
Copy-Item "$root\after\interaction.csv" $dir -Force
foreach($case in 'freeze','churn','truncated'){
    $p=Import-Csv "$root\after\interaction-process.csv"
    if($case -eq 'freeze'){$p[4].wgc=$p[2].wgc;$reason='WGC froze*'}
    if($case -eq 'churn'){$p[10].sessionStarts=([int]$p[7].sessionStarts+2);$reason='Moving a peer*'}
    if($case -eq 'truncated'){$p=$p[0..18];$reason='Incomplete run'}
    $p|Export-Csv -NoTypeInformation "$dir\interaction-process.csv"
    Confirm-Rejection $dir $reason
}
