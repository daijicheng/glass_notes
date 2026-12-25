param(
    [string]$OutputDir = "$PSScriptRoot\release\GlassNote",
    [switch]$CreateZip
)

$ErrorActionPreference = "Stop"

Write-Host "Publishing GlassNote (1B Trimmed + ReadyToRun 4-file portable build)..." -ForegroundColor Cyan

Remove-Item -Recurse -Force "$PSScriptRoot\GlassNote\obj\Release\net8.0\win-x64" -ErrorAction SilentlyContinue
if (Test-Path $OutputDir) {
    Remove-Item -Recurse -Force $OutputDir
}

dotnet publish "$PSScriptRoot\GlassNote\GlassNote.csproj" `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=false `
    -p:EnableCompressionInSingleFile=false `
    -p:PublishTrimmed=true `
    -p:TrimMode=partial `
    -p:PublishReadyToRun=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $OutputDir

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Strip unused NuGet native debug symbols (~100 MB) and XML docs
Remove-Item (Join-Path $OutputDir "*.pdb") -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $OutputDir "*.xml") -Force -ErrorAction SilentlyContinue

$files = Get-ChildItem $OutputDir -Recurse -File
$totalMb = [Math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 2)
Write-Host "Done: $($files.Count) files, $totalMb MB -> $OutputDir" -ForegroundColor Green
$files | Select-Object Name, @{N='MB';E={[Math]::Round($_.Length/1MB,2)}} | Format-Table -AutoSize

if ($CreateZip) {
    $zipPath = Join-Path (Split-Path $OutputDir -Parent) "GlassNote-v1.0.0-win-x64.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path "$OutputDir\*" -DestinationPath $zipPath -CompressionLevel Optimal
    $zipMb = [Math]::Round((Get-Item $zipPath).Length / 1MB, 2)
    Write-Host "Release archive created: $zipPath ($zipMb MB)" -ForegroundColor Green
}
