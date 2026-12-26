param(
    [string]$OutputDir = "$PSScriptRoot\release\GlassNote-Native"
)

# Keep the current portable release and the user's data separate.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'GlassNote\GlassNote.csproj'
$staging = Join-Path $PSScriptRoot 'GlassNote\bin\NativePublish\win-x64'
dotnet publish $project -c Release -r win-x64 -o $staging `
    -p:PublishAot=true -p:IlcOptimizationPreference=Size `
    -p:DebugType=None -p:StripSymbols=true
if ($LASTEXITCODE -ne 0) { throw "NativeAOT publish failed ($LASTEXITCODE)" }

$files = 'GlassNote.exe', 'av_libglesv2.dll', 'libHarfBuzzSharp.dll', 'libSkiaSharp.dll'
foreach ($name in $files) {
    if (!(Test-Path -LiteralPath (Join-Path $staging $name) -PathType Leaf)) {
        throw "Missing native output: $name"
    }
}
$null = New-Item -ItemType Directory -Path $OutputDir -Force
foreach ($name in $files) {
    Copy-Item -LiteralPath (Join-Path $staging $name) -Destination $OutputDir -Force
}
