using namespace System.Windows
using namespace System.Windows.Media
using namespace System.Windows.Media.Imaging

# Render the Correspo mark from paths in a 256-unit square. Run with PowerShell on Windows.
# -Draw gives only the drawing to another script and writes nothing.
param([switch]$Draw)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase

function New-Frame([int]$size, [double]$share = 1) {
    $visual = [DrawingVisual]::new()
    $drawing = $visual.RenderOpen()
    $drawing.PushTransform([MatrixTransform]::new($share * $size / 256.0, 0, 0, $share * $size / 256.0, $size * (1 - $share) / 2, $size * (1 - $share) / 2))
    function Paint-Shape([string]$path, [string[]]$colors, [double]$tilt = 0) {
        $brush = [LinearGradientBrush]::new()
        $brush.StartPoint = [Point]::new(0, 0)
        $brush.EndPoint = [Point]::new($tilt, 1)
        for ($i = 0; $i -lt $colors.Count; $i++) {
            $color = [ColorConverter]::ConvertFromString('#' + $colors[$i])
            $brush.GradientStops.Add([GradientStop]::new($color, $i / ($colors.Count - 1.0)))
        }
        $drawing.DrawGeometry($brush, $null, [Geometry]::Parse($path))
    }
    # The owner's choice (option B, 22 December 2026): an open envelope with rounded corners in one blue hue,
    # and the three steps Correspo shares with Foldera in pale blues. No second colour. Made taller the day after, at the owner's wish: it fills its square.
    Paint-Shape 'M10 112 Q10 96 22 87 L98 27 Q128 3 158 27 L234 87 Q246 96 246 112 V152 H10 Z' '4A6CEB','2B49C8' 0.2
    Paint-Shape 'M38 74 Q38 54 58 54 H198 Q218 54 218 74 V196 H38 Z' 'FFFFFF','DCEAFF' 0.15
    Paint-Shape 'M8 116 Q8 97 24 107 L106 163 Q128 178 150 163 L232 107 Q248 97 248 116 V216 Q248 244 220 244 H36 Q8 244 8 216 Z' '66BDFF','2E83F5','1D58DB' 0.22
    Paint-Shape 'M101 244 Q118 244 118 227 V210 Q118 194 134 194 H171 V244 Z' '8FC4FF','7AB5FF' 0.2
    Paint-Shape 'M136 244 Q153 244 153 227 V191 Q153 175 169 175 H205 V244 Z' 'B4D8FF','9FCBFF' 0.2
    Paint-Shape 'M171 244 Q188 244 188 227 V172 Q188 156 204 156 H248 V216 Q248 244 220 244 Z' 'DDEEFF','C8E2FF' 0.2
    $drawing.Pop()
    $drawing.Close()
    $bitmap = [RenderTargetBitmap]::new($size, $size, 96, 96, [PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [PngBitmapEncoder]::new()
    $encoder.Frames.Add([BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    $encoder.Save($stream)
    return ,$stream.ToArray()
}

if ($Draw) { return }
$sizes = 16,20,24,28,32,36,40,44,48,60,64,80,96,128,256
$frames = @{}
foreach ($size in $sizes) { $frames[$size] = New-Frame $size }
$offset = 6 + 16 * $sizes.Count
$stream = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($stream)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    foreach ($size in $sizes) {
        $writer.Write([byte]($size % 256))
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$size].Length)
        $writer.Write([uint32]$offset)
        $offset += $frames[$size].Length
    }
    foreach ($size in $sizes) { $writer.Write([byte[]]$frames[$size]) }
    [IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'src\Correspo.App\correspo.ico'), $stream.ToArray())
} finally { $writer.Dispose() }
$null = New-Item -ItemType Directory -Force "$PSScriptRoot/evidence"
if ($true) {
    foreach ($size in 16,24,32,48,256) {
        [IO.File]::WriteAllBytes("$PSScriptRoot/evidence/icon-$size.png", $frames[$size])
    }
}
