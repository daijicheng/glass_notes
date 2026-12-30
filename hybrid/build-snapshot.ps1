# Optional isolated build for workspaces where MSBuild cannot consume checked-out files.
# Git reads the current sources directly. It never stages changes in the user's index.
param([string]$OutputDir = "$PSScriptRoot\..\release\GlassNote-Hybrid-v3.5.1",[switch]$CompileOnly)
$ErrorActionPreference='Stop'
if($PSVersionTable.PSVersion.Major -lt 7 -and (Get-Command pwsh.exe -ErrorAction SilentlyContinue)){
    & pwsh.exe -NoProfile -File $PSCommandPath -OutputDir $OutputDir -CompileOnly:$CompileOnly
    if($LASTEXITCODE){throw 'Snapshot build failed'}
    return
}
$dir=Join-Path $env:TEMP ("GlassHybrid-"+[guid]::NewGuid())
$null=New-Item -ItemType Directory $dir
$names='GIT_INDEX_FILE','GIT_OBJECT_DIRECTORY','GIT_ALTERNATE_OBJECT_DIRECTORIES'
$original=@{}
foreach($name in $names){$original[$name]=[Environment]::GetEnvironmentVariable($name)}
Push-Location "$PSScriptRoot\.."
try {
    $env:GIT_INDEX_FILE=Join-Path $dir 'index'
    $env:GIT_OBJECT_DIRECTORY=(New-Item -ItemType Directory "$dir\objects").FullName
    $env:GIT_ALTERNATE_OBJECT_DIRECTORIES=$null
    git read-tree --empty
    if($LASTEXITCODE){throw 'Cannot create isolated index'}
    $shader='libs/LiquidGlassAvaloniaUI/LiquidGlassAvaloniaUI/Assets/Shaders/LiquidGlassSingle.sksl'
    git -c core.safecrlf=false add -- hybrid/Engine hybrid/Managed hybrid/build.ps1 hybrid/GlassNote.Hybrid.sln hybrid/tests 'hybrid/test-*.ps1' $shader
    if($LASTEXITCODE){throw 'Cannot snapshot sources'}
    $tree=git write-tree
    if($LASTEXITCODE){throw 'Cannot write snapshot'}
    git archive -o "$dir\src.zip" $tree
    if($LASTEXITCODE){throw 'Cannot archive snapshot'}
} finally {
    Pop-Location
    foreach($name in $names){[Environment]::SetEnvironmentVariable($name,$original[$name])}
}
Expand-Archive "$dir\src.zip" $dir
Write-Host "Build directory $dir"
& "$dir\hybrid\build.ps1" -OutputDir $OutputDir -CompileOnly:$CompileOnly
