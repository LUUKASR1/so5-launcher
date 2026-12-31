param([string]$Saida)
Add-Type -AssemblyName System.Drawing
$tam = 16,24,32,48,64,128,256; $pngs = @()
foreach ($t in $tam) {
  $b = New-Object Drawing.Bitmap $t,$t; $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $g.ScaleTransform($t/256, $t/256)
  $r = 56; $c = New-Object Drawing.Drawing2D.GraphicsPath
  $c.AddArc(0,0,$r*2,$r*2,180,90); $c.AddArc(256-$r*2,0,$r*2,$r*2,270,90); $c.AddArc(256-$r*2,256-$r*2,$r*2,$r*2,0,90); $c.AddArc(0,256-$r*2,$r*2,$r*2,90,90); $c.CloseFigure()
  $sky = New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.Point 0,0),(New-Object Drawing.Point 0,256),([Drawing.Color]::FromArgb(6,24,44)),([Drawing.Color]::FromArgb(28,110,160))
  $g.FillPath($sky,$c); $g.SetClip($c)
  $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255,196,107))),160,118,62,62)
  $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(214,241,240))),-62,146,380,380)
  $sea = New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.Point 0,150),(New-Object Drawing.Point 0,262),([Drawing.Color]::FromArgb(70,190,222)),([Drawing.Color]::FromArgb(9,62,104))
  $g.FillEllipse($sea,-62,155,380,380)
  $p = New-Object Drawing.Drawing2D.GraphicsPath; $x=98; $y=88; $m=70
  $p.AddBezier($x,($y-$m),($x+7),($y-14),($x+14),($y-7),($x+$m),$y); $p.AddBezier(($x+$m),$y,($x+14),($y+7),($x+7),($y+14),$x,($y+$m)); $p.AddBezier($x,($y+$m),($x-7),($y+14),($x-14),($y+7),($x-$m),$y); $p.AddBezier(($x-$m),$y,($x-14),($y-7),($x-7),($y-14),$x,($y-$m))
  if ($t -le 32) { $g.DrawPath((New-Object Drawing.Pen ([Drawing.Color]::White),12),$p) }
  $g.FillPath([Drawing.Brushes]::White,$p)
  $ms = New-Object IO.MemoryStream; $b.Save($ms,[Drawing.Imaging.ImageFormat]::Png); $pngs += ,$ms.ToArray(); $g.Dispose(); $b.Dispose()
}
$o = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $o
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$tam.Count); $off = 6 + 16*$tam.Count
for ($i=0; $i -lt $tam.Count; $i++) { $d = if ($tam[$i] -eq 256) {0} else {$tam[$i]}; $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$off); $off += $pngs[$i].Length }
foreach ($x in $pngs) { $w.Write($x) }
[IO.File]::WriteAllBytes("$Saida\icone.ico", $o.ToArray()); [IO.File]::WriteAllBytes("$Saida\icone.png", $pngs[-1])
