param([Parameter(Mandatory=$true)][string]$Exe,[string]$ReportDir,[switch]$Tall,[switch]$MovePointer)
$ErrorActionPreference='Stop'
if(!$ReportDir){$ReportDir=Join-Path $env:TEMP ("GlassNote-proxy-"+[guid]::NewGuid())}
$dir=(New-Item -Type Directory -Path $ReportDir).FullName
Add-Type -Path "$PSScriptRoot\tests\ProxyProbe.cs" -ReferencedAssemblies System.Drawing,System.Windows.Forms
[ProxyProbe]::Run((Resolve-Path -LiteralPath $Exe).Path,$dir,$Tall.IsPresent,$MovePointer.IsPresent)
Write-Host "PASS proxy $dir"
