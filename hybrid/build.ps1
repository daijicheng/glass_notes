param([string]$OutputDir = "$PSScriptRoot\..\release\GlassNote-Hybrid-v3.5.1",[switch]$CompileOnly)
$ErrorActionPreference='Stop'
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
if(!$msbuild){throw 'Install VS 2022 with MSVC v143 and the Windows SDK.'}
if(!(Get-Command dotnet -ErrorAction SilentlyContinue) -and (Test-Path "$HOME\.dotnet\dotnet.exe")) {
    $env:DOTNET_ROOT="$HOME\.dotnet"
    $env:PATH="$env:DOTNET_ROOT;$env:PATH"
}
& $msbuild "$PSScriptRoot\Engine\GlassEngine.vcxproj" /p:Configuration=Release /p:Platform=x64 /v:minimal /nologo
if($LASTEXITCODE){throw 'GlassEngine failed'}
$stage=Join-Path $PSScriptRoot 'Managed\bin\standalone'
dotnet publish "$PSScriptRoot\Managed\GlassNote.Hybrid.csproj" -c Release -r win-x64 -o $stage
if($LASTEXITCODE){throw 'NativeAOT publish failed'}
if($CompileOnly){Write-Host "Unverified build staged in $stage";return}
& "$PSScriptRoot\test-release.ps1" -Exe "$stage\GlassNote.Hybrid.exe"
$null=New-Item -ItemType Directory -Force -Path $OutputDir
Copy-Item -LiteralPath "$stage\GlassNote.Hybrid.exe" -Destination $OutputDir -Force
Get-Item -LiteralPath "$OutputDir\GlassNote.Hybrid.exe" | Select-Object FullName,Length
