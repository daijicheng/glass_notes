param([string]$Fxc, [string]$Out)
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath $Fxc)) {
    $Fxc = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\fxc.exe" |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (!$Fxc) {throw 'Install the Windows SDK x64 shader compiler.'}
$null = New-Item -ItemType Directory -Force $Out
$inputFile = Join-Path $PSScriptRoot '../../libs/LiquidGlassAvaloniaUI/LiquidGlassAvaloniaUI/Assets/Shaders/LiquidGlassSingle.sksl'
$src = [IO.File]::ReadAllText($inputFile)
if (!$src.Contains('half4 main(float2 coord)')) { throw 'Unexpected shader entry point' }
$src = $src.Substring($src.IndexOf('const float PI'))
$src = $src.Replace('inversesqrt(', 'rsqrt(')
$src = $src.Replace('half4 main(', 'float4 lens(').Replace('mix(', 'lerp(')
$src = $src.Replace('u_blurredBg.eval(', 'blurAt(').Replace('u_bg.eval(', 'sharpAt(')
$src = $src.Replace('atan(', 'atan2(').Replace('atan2(slope)', 'atan(slope)')
$src = $src.Replace('SRGB_TO_RGB(srgb) * RGB_TO_XYZ_M','mul(RGB_TO_XYZ_M, SRGB_TO_RGB(srgb))')
$src = $src.Replace('xyz * XYZ_TO_RGB_M','mul(XYZ_TO_RGB_M, xyz)')
$src = $src.Replace('u_contourPoints[0].w','(PI/max(1.0,u_halfSize.x+u_halfSize.y+(PI*.5-2)*u_radius))')
$src = $src -replace '(?m)^const ', 'static const '
$src = $src -replace '\bhalf([34]?)\b','float$1'
$src = $src -replace 'float([234])\(([\w.]+)\)', '(float$1)($2)'
$src = $src.Replace("`r`n","`n")
$src = $src.Replace("for (int i = 0; i < 8; i++) {`n        float2 offset", "for (int iteration = 0; iteration < 8; iteration++) {`n        float2 offset")
[IO.File]::WriteAllText((Join-Path $Out 'Optics.hlsli'), $src)
foreach($entry in 'vertex','capture','blur','different','overlay','luminance','glass','toolbar') {
    $profile = if ($entry -eq 'vertex') { 'vs_5_0' } else { 'ps_5_0' }
    & $Fxc /nologo /O3 /T $profile /E $entry /Vn "code_$entry" /I $Out /Fh "$Out\code_$entry.h" "$PSScriptRoot\Glass.hlsl"
    if($LASTEXITCODE){throw "Shader failed: $entry"}
}
