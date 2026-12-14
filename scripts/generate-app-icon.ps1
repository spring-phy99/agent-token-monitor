[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$root=Split-Path -Parent $PSScriptRoot
$assets=Join-Path $root 'assets'
$previews=Join-Path $root 'artifacts\verification\v0.6.12'
[IO.Directory]::CreateDirectory($assets) | Out-Null
[IO.Directory]::CreateDirectory($previews) | Out-Null
$svg=@'
<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
  <title>Codex Token Monitor</title>
  <rect x="8" y="8" width="240" height="240" rx="54" fill="#0067C0"/>
  <path d="M58 108L38 128L58 148M198 108L218 128L198 148" fill="none" stroke="#BFE3FF" stroke-width="12" stroke-linecap="round" stroke-linejoin="round"/>
  <g fill="#FFFFFF">
    <rect x="92" y="124" width="18" height="60" rx="5"/>
    <rect x="120" y="96" width="18" height="88" rx="5"/>
    <rect x="148" y="68" width="18" height="116" rx="5"/>
  </g>
</svg>
'@
[IO.File]::WriteAllText((Join-Path $assets 'app-icon.svg'),$svg,[Text.UTF8Encoding]::new($false))
function Rounded([single]$x,[single]$y,[single]$w,[single]$h,[single]$radius){
 $path=[Drawing.Drawing2D.GraphicsPath]::new();$diameter=2*$radius
 $path.AddArc($x,$y,$diameter,$diameter,180,90);$path.AddArc(($x+$w-$diameter),$y,$diameter,$diameter,270,90)
 $path.AddArc(($x+$w-$diameter),($y+$h-$diameter),$diameter,$diameter,0,90);$path.AddArc($x,($y+$h-$diameter),$diameter,$diameter,90,90);$path.CloseFigure()
 return $path
}
$sizes=@(16,20,24,32,40,48,64,96,128,256)
$images=[Collections.Generic.List[byte[]]]::new()
foreach($size in $sizes){
 $large=[Drawing.Bitmap]::new($size*4,$size*4,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
 $g=[Drawing.Graphics]::FromImage($large)
 try {
  $g.SmoothingMode=[Drawing.Drawing2D.SmoothingMode]::AntiAlias;$g.ScaleTransform(($size*4/256.0),($size*4/256.0))
  $blue=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#0067C0'));$white=[Drawing.SolidBrush]::new([Drawing.Color]::White)
  $background=Rounded 8 8 240 240 54
  $pen=[Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml('#BFE3FF'),12)
  $pen.StartCap=$pen.EndCap=[Drawing.Drawing2D.LineCap]::Round;$pen.LineJoin=[Drawing.Drawing2D.LineJoin]::Round
  try {
   $g.FillPath($blue,$background)
   $g.DrawLines($pen,[Drawing.PointF[]]@([Drawing.PointF]::new(58,108),[Drawing.PointF]::new(38,128),[Drawing.PointF]::new(58,148)))
   $g.DrawLines($pen,[Drawing.PointF[]]@([Drawing.PointF]::new(198,108),[Drawing.PointF]::new(218,128),[Drawing.PointF]::new(198,148)))
   foreach($bar in @(@(92,124,60),@(120,96,88),@(148,68,116))){$shape=Rounded $bar[0] $bar[1] 18 $bar[2] 5;try{$g.FillPath($white,$shape)}finally{$shape.Dispose()}}
  } finally {$pen.Dispose();$background.Dispose();$blue.Dispose();$white.Dispose()}
 } finally {$g.Dispose()}
 $bitmap=[Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
 $g=[Drawing.Graphics]::FromImage($bitmap)
 try {
  $g.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic;$g.CompositingQuality=[Drawing.Drawing2D.CompositingQuality]::HighQuality
  $g.DrawImage($large,[Drawing.Rectangle]::new(0,0,$size,$size))
 } finally {$g.Dispose();$large.Dispose()}
 $stream=[IO.MemoryStream]::new()
 try{$bitmap.Save($stream,[Drawing.Imaging.ImageFormat]::Png);$images.Add($stream.ToArray());$bitmap.Save((Join-Path $previews ("icon-$size.png")),[Drawing.Imaging.ImageFormat]::Png)}finally{$stream.Dispose();$bitmap.Dispose()}
}
$file=[IO.File]::Create((Join-Path $assets 'app-icon.ico'));$writer=[IO.BinaryWriter]::new($file)
try{
 $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$sizes.Count)
 $offset=6+16*$sizes.Count
 for($i=0;$i -lt $sizes.Count;$i++){
  $dimension=if($sizes[$i] -eq 256){0}else{$sizes[$i]}
  $writer.Write([byte]$dimension);$writer.Write([byte]$dimension);$writer.Write([byte]0);$writer.Write([byte]0)
  $writer.Write([uint16]1);$writer.Write([uint16]32);$writer.Write([uint32]$images[$i].Length);$writer.Write([uint32]$offset);$offset+=$images[$i].Length
 }
 foreach($bytes in $images){$writer.Write($bytes)}
}finally{$writer.Dispose()}
$sheet=[Drawing.Bitmap]::new(600,200);$g=[Drawing.Graphics]::FromImage($sheet)
try{
 $g.Clear([Drawing.ColorTranslator]::FromHtml('#F3F5F9'))
 $dark=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#1C2434'));try{$g.FillRectangle($dark,0,100,600,100)}finally{$dark.Dispose()}
 $x=18
 foreach($size in @(16,24,32,48,64,96,128)){
  $image=[Drawing.Image]::FromFile((Join-Path $previews ("icon-$size.png")))
  try{
   $display=[Math]::Min($size,80);$g.DrawImage($image,[Drawing.Rectangle]::new($x,(50-[int]($display/2)),$display,$display));$g.DrawImage($image,[Drawing.Rectangle]::new($x,(150-[int]($display/2)),$display,$display))
  }finally{$image.Dispose()};$x+=[Math]::Max(48,$display+20)
 }
 $sheet.Save((Join-Path $previews 'icon-sizes.png'),[Drawing.Imaging.ImageFormat]::Png)
}finally{$g.Dispose();$sheet.Dispose()}
[ordered]@{icon=(Join-Path $assets 'app-icon.ico');sizes=$sizes;sha256=(Get-FileHash -LiteralPath (Join-Path $assets 'app-icon.ico')).Hash;source='authored SVG geometry; transparent 32-bit PNG ICO entries'} | ConvertTo-Json
