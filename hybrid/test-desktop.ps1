param([Parameter(Mandatory=$true)][string]$Exe,[string]$ReportDir,[switch]$LongRun)
$ErrorActionPreference='Stop'
if(!$ReportDir){$ReportDir=Join-Path $env:TEMP ("GlassNote-desktop-"+[guid]::NewGuid())}
$dir=(New-Item -Type Directory -Path $ReportDir).FullName
Add-Type -Path "$PSScriptRoot\tests\DesktopProbe.cs" -ReferencedAssemblies System.Drawing,System.Windows.Forms
[DesktopProbe]::Run((Resolve-Path -LiteralPath $Exe).Path,$dir,$LongRun.IsPresent)
$rows=@(Import-Csv "$dir\desktop.csv")
$expected=if($LongRun){46}else{11}
if($rows.Count -ne $expected -or [int]$rows[-1].captureErrors -ne 0 -or [int]$rows[-1].dragFrames -lt 30){throw 'Desktop capture failed'}
Write-Host "PASS desktop $dir"
