param([Parameter(Mandatory=$true)][string]$Exe,
    [ValidateSet('Explorer','Edge','Code','CLion')][string]$App='Explorer',
    [ValidateRange(1,15)][int]$Cycles=3,[string]$ClionPath,[string]$ReportDir,[switch]$Unpinned,[switch]$Fast)
$ErrorActionPreference='Stop'
$Exe=(Resolve-Path -LiteralPath $Exe).Path
$id='GlassPeer-'+[guid]::NewGuid().ToString('N').Substring(0,12)
$root=Join-Path $env:TEMP $id
if(!$ReportDir){$ReportDir="$root-results"}
$dir=(New-Item -Type Directory -Path $ReportDir).FullName
$null=New-Item -Type Directory -Path $root
Write-Host "$App $dir"
$source="$root\$id.cpp"
[IO.File]::WriteAllText($source,"int main() { return 0; }")
switch($App){
    Explorer {$program="$env:windir\explorer.exe";$name='explorer';$options="/n,`"$root`""}
    Edge {
        $program="${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
        $name='msedge'
        $html="$root\$id.html"
        [IO.File]::WriteAllText($html,"<title>$id</title><style>body{animation:test 800ms infinite steps(1)}@keyframes test{0%{background:red}50%{background:blue}}</style>")
        $options="--no-first-run --no-default-browser-check --disable-background-networking --user-data-dir=`"$root\profile`" --app=`"$(([uri]$html).AbsoluteUri)`""
    }
    Code {
        $program="$env:LOCALAPPDATA\Programs\Microsoft VS Code\Code.exe";$name='Code'
        $options="--disable-extensions --skip-welcome --skip-release-notes --new-window --user-data-dir `"$root\profile`" --extensions-dir `"$root\ext`" `"$source`""
    }
    CLion {
        if(Get-Process clion64 -ErrorAction SilentlyContinue){throw 'Close CLion before testing to avoid reusing an existing window'}
        $program=$ClionPath;$name='clion64'
        if(!$program){$program=Get-ChildItem "$env:ProgramFiles\JetBrains\CLion*\bin\clion64.exe"|Select-Object -Last 1 -ExpandProperty FullName}
        $options="-e `"$source`""
    }
}
if(!$program -or !(Test-Path -LiteralPath $program)){throw "$App executable unavailable"}
Add-Type -Path "$PSScriptRoot\tests\RealPeers.cs" -ReferencedAssemblies System.Drawing,System.Windows.Forms
$result='FAIL'
try{
    [RealPeers]::Run($Exe,$dir,$id,$program,$options,$name,$Cycles,$Unpinned.IsPresent,$Fast.IsPresent)
    $rows=@(Import-Csv "$dir\process.csv")
    $last=$rows[-1]
    if($rows.Count -ne 18+6*$Cycles+11*[int]$Fast.IsPresent -or [int]$last.dragFrames -lt 30 -or [int]$last.captureErrors -gt 0){throw 'Incomplete drag or capture failure'}
    $result='PASS'
}finally{
    [pscustomobject]@{app=$App;version=(Get-Item $program).VersionInfo.FileVersion;fast=$Fast.IsPresent;unpinned=$Unpinned.IsPresent;cycles=$Cycles;result=$result;sha256=(Get-FileHash $Exe).Hash} |
        ConvertTo-Json | Set-Content "$dir\result.json" -Encoding UTF8
    Write-Host "$result $dir"
}
