#requires -Version 7.0
param([string]$OutputDir = (Join-Path $PSScriptRoot "..\src\StreamStudio.App\Assets"))
Add-Type -AssemblyName System.Drawing.Common
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$sizes = @(16,20,24,32,40,48,64,256)
function New-Bitmap([int]$size, [string]$badge) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $rect = [System.Drawing.RectangleF]::new(0,0,$size,$size)
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $r = [Math]::Max(4, $size * .22)
    $path.AddArc(0,0,$r*2,$r*2,180,90); $path.AddArc($size-$r*2,0,$r*2,$r*2,270,90); $path.AddArc($size-$r*2,$size-$r*2,$r*2,$r*2,0,90); $path.AddArc(0,$size-$r*2,$r*2,$r*2,90,90); $path.CloseFigure()
    $brush = [System.Drawing.Drawing2D.LinearGradientBrush]::new($rect, [System.Drawing.ColorTranslator]::FromHtml('#7C3AED'), [System.Drawing.ColorTranslator]::FromHtml('#DB2777'), 45)
    $g.FillPath($brush,$path)
    $pen = [System.Drawing.Pen]::new([System.Drawing.Color]::White, [Math]::Max(1.5,$size*.055))
    $cx=$size*.5; $cy=$size*.52
    $g.DrawEllipse($pen, [float]($cx-$size*.11), [float]($cy-$size*.11), [float]($size*.22), [float]($size*.22))
    $g.DrawArc($pen, [float]($cx-$size*.25), [float]($cy-$size*.25), [float]($size*.5), [float]($size*.5), 300, 120)
    $g.DrawArc($pen, [float]($cx-$size*.37), [float]($cy-$size*.37), [float]($size*.74), [float]($size*.74), 305, 110)
    $g.DrawArc($pen, [float]($cx-$size*.25), [float]($cy-$size*.25), [float]($size*.5), [float]($size*.5), 120, 120)
    $g.DrawArc($pen, [float]($cx-$size*.37), [float]($cy-$size*.37), [float]($size*.74), [float]($size*.74), 125, 110)
    if ($badge) {
        $color = if ($badge -eq 'live') { [System.Drawing.Color]::FromArgb(255,239,68,68) } else { [System.Drawing.Color]::FromArgb(255,245,158,11) }
        $g.FillEllipse([System.Drawing.SolidBrush]::new($color), [float]($size*.64), [float]($size*.08), [float]($size*.26), [float]($size*.26))
        $g.DrawEllipse([System.Drawing.Pen]::new([System.Drawing.Color]::White, [Math]::Max(1,$size*.025)), [float]($size*.64), [float]($size*.08), [float]($size*.26), [float]($size*.26))
    }
    $g.Dispose()
    return $bmp
}
function Write-Ico([string]$path, [string]$badge) {
    $pngs = foreach ($s in $sizes) { $bmp=New-Bitmap $s $badge; $ms=[System.IO.MemoryStream]::new(); $bmp.Save($ms,[System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose(); ,@($s,$ms.ToArray()) }
    $fs=[System.IO.File]::Create($path); $bw=[System.IO.BinaryWriter]::new($fs)
    $bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$pngs.Count)
    $offset = 6 + 16*$pngs.Count
    foreach ($p in $pngs) { $s=[int]$p[0]; $bytes=[byte[]]$p[1]; $dim = if ($s -eq 256) { 0 } else { $s }; $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$bytes.Length); $bw.Write([UInt32]$offset); $offset += $bytes.Length }
    foreach ($p in $pngs) { $bw.Write([byte[]]$p[1]) }
    $bw.Dispose(); $fs.Dispose()
}
Write-Ico (Join-Path $OutputDir 'StreamStudio.ico') ''
Write-Ico (Join-Path $OutputDir 'StreamStudio-live.ico') 'live'
Write-Ico (Join-Path $OutputDir 'StreamStudio-problem.ico') 'problem'

