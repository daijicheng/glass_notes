param([Parameter(Mandatory=$true)][string]$Directory)
$ErrorActionPreference='Stop'
$process=@(Import-Csv -LiteralPath "$Directory\interaction-process.csv")
$checks=@(Import-Csv -LiteralPath "$Directory\interaction.csv")
if(!$process.Count){throw 'Missing process telemetry'}
$last=$process[-1]
foreach($column in 'second','wgc','dragFrames','sessionStarts','captureErrors'){
    if($last.$column -notmatch '^\d+$'){throw "No usable $column telemetry"}
}
# Moving or resizing a window cannot justify opening another session for
# each new rectangle. Allow the scripted z-order and visibility transitions.
if([int]$last.sessionStarts -gt 12){throw "Capture churn: $($last.sessionStarts) sessions"}
if([int]$last.captureErrors -gt 1){throw "Capture errors: $($last.captureErrors)"}
if($process.Count -ne 22){throw 'Incomplete run'}
for($i=0;$i -lt 22;$i++){
    if([int]$process[$i].second -ne ($i+1)){throw 'Non-contiguous telemetry'}
}
if(([int]$process[10].sessionStarts-[int]$process[7].sessionStarts) -gt 1){throw 'Moving a peer reopened its capture session'}
if([int]$last.dragFrames -lt 220){throw "Only $($last.dragFrames) commits in four seconds"}
if([int]$process[4].wgc -le [int]$process[2].wgc){throw 'WGC froze while dragging'}
$required='partial-white','uncovered-black','after-drag','moving-white','moved-away','returned','resized',
          'raised-no-ghost','lowered','minimized','restored','tooltip-gone','after-restore','closed-no-ghost','completed'
foreach($step in $required){
    $matchesForStep=@($checks|Where-Object {$_.step -eq $step})
    if($matchesForStep.Count -ne 1 -or $matchesForStep[0].result -ne 'PASS'){throw "Missing or failed step $step"}
}
if(@($checks|Where-Object {$_.result -ne 'PASS'}).Count){throw 'Interaction checks failed'}
"PASS interaction: $($checks.Count) steps, $($last.sessionStarts) sessions, $($last.captureErrors) errors, $($last.dragFrames) commits"
