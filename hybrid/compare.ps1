param([string]$Reference,[string]$Candidate,[switch]$AllStyles)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
public class PixelCompare {
    public static double[] Measure(string before,string after,bool glass) {
        using(var a=new Bitmap(before))
        using(var b=new Bitmap(after)){
            if(a.Size!=b.Size)throw new ArgumentException("Window sizes differ");
            long sum=0, near=0, count=0;
            for(int y=0;y<a.Height;y++)
            for(int x=0;x<a.Width;x++){
                if(glass && x>=20 && x<335 && y>=25 && y<105)continue;
                var u=a.GetPixel(x,y);var v=b.GetPixel(x,y);
                int r=Math.Abs(u.R-v.R),g=Math.Abs(u.G-v.G),bl=Math.Abs(u.B-v.B);
                sum+=r+g+bl;
                if(r<=3&&g<=3&&bl<=3)near++;
                count++;
            }
            return new double[]{sum/(3.0*count),near*100.0/count};
        }
    }
}
'@
if($AllStyles){
    $styles='Clear','Regular','Amber','Frosted','Dark','Lens'
    $Reference=$Candidate="$PSScriptRoot\results\v3"
}else{$styles=@('')}
foreach($style in $styles){
    foreach($bg in 'white','black','grid'){
        $a=$b="$bg.png"
        if($style){$a="original-$style-$bg.png";$b="hybrid-$style-$bg.png"}
        foreach($glass in $false,$true){
            $values=[PixelCompare]::Measure("$Reference\$a","$Candidate\$b",$glass)
            [pscustomobject]@{style=$style;scene=$bg;excludeTitle=$glass;mae=[math]::Round($values[0],3);within3Pct=[math]::Round($values[1],2)}
        }
    }
}
