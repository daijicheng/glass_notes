param([Parameter(Mandatory=$true)][string]$Exe,[string]$Output)
$ErrorActionPreference='Stop'
if(!$Output){$Output=Join-Path $env:TEMP ("GlassInteraction-"+[guid]::NewGuid())}
$null=New-Item -Type Directory $Output
$Output=(Resolve-Path $Output).Path
"Interaction logs $Output"
Add-Type -Path "$PSScriptRoot\tests\InteractionProbe.cs" -ReferencedAssemblies System.Windows.Forms,System.Drawing
try{
    [InteractionProbe]::Run((Resolve-Path $Exe).Path,$Output)
}finally{
    if(Test-Path "$Output\interaction.csv"){[IO.File]::ReadAllText("$Output\interaction.csv")}
}
& "$PSScriptRoot\tests\Assert-Interaction.ps1" -Directory $Output
