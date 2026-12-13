[CmdletBinding()]
param([switch]$PosterOnly)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'src/StremioXboxPrototype/Assets'
$store = Join-Path $root 'store-assets'
$iconPath = Join-Path $assets 'Brand/LargeTile.scale-100.png'
$wordmark = 'OpenStream TV'

# Render the mark directly at each package size. Its paths use SVG/WPF shared geometry syntax.
function Write-PackageIcons {
    Add-Type -AssemblyName PresentationCore,WindowsBase
    [xml]$mark = Get-Content (Join-Path $assets 'MediaBrowserMark.svg') -Raw
    $svg = $mark.svg
    $background = [Windows.Media.BrushConverter]::new().ConvertFromString($svg.rect.fill)
    $arrow = [Windows.Media.BrushConverter]::new().ConvertFromString($svg.path[1].fill)
    $gradient = $svg.defs.linearGradient
    $ring = [Windows.Media.LinearGradientBrush]::new(
        [Windows.Media.ColorConverter]::ConvertFromString($gradient.stop[0].'stop-color'),
        [Windows.Media.ColorConverter]::ConvertFromString($gradient.stop[1].'stop-color'),
        [Windows.Point]::new(0.22,0), [Windows.Point]::new(0.78,1))
    $visual = [Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    $context.DrawRoundedRectangle($background, $null, [Windows.Rect]::new(0,0,1000,1000), $svg.rect.rx, $svg.rect.rx)
    $context.DrawGeometry($ring, $null, [Windows.Media.Geometry]::Parse($svg.path[0].d))
    $context.DrawGeometry($arrow, $null, [Windows.Media.Geometry]::Parse($svg.path[1].d))
    $context.Close()
    $icons = Get-ChildItem -Path $assets,(Join-Path $assets 'Brand') -File -Filter '*.png' |
        Where-Object Name -Match '^(LargeTile|SmallTile|Square150x150Logo|Square44x44Logo|StoreLogo)\.'
    foreach ($file in $icons) {
        $old = [Drawing.Image]::FromFile($file.FullName)
        try { $size = $old.Width } finally { $old.Dispose() }
        $visual.Transform = [Windows.Media.ScaleTransform]::new($size / 1000, $size / 1000)
        $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $bitmap.Render($visual)
        $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $stream = [IO.File]::Create($file.FullName)
        try { $encoder.Save($stream) } finally { $stream.Dispose() }
    }
}

if (!$PosterOnly) { Write-PackageIcons }

function Write-BrandArtwork {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][System.Drawing.Image]$Icon,
        [switch]$Landscape,
        [int]$Width,
        [int]$Height
    )

    if (-not $Width -and -not $Height) {
        $original = [System.Drawing.Image]::FromFile($Path)
        try {
            $Width = $original.Width
            $Height = $original.Height
        }
        finally {
            $original.Dispose()
        }
    }

    $bitmap = [System.Drawing.Bitmap]::new($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $bounds = [System.Drawing.Rectangle]::new(0, 0, $width, $height)
    $background = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        $bounds, [System.Drawing.ColorTranslator]::FromHtml('#080A12'),
        [System.Drawing.ColorTranslator]::FromHtml('#102839'), [single]35
    )
    $fontSize = if ($Landscape) { $height * 0.15 } else { $width * 0.10 }
    $font = [System.Drawing.Font]::new(
        'Segoe UI', [single]$fontSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel
    )
    $alignment = [System.Drawing.StringFormat]::new()
    $alignment.Alignment = [System.Drawing.StringAlignment]::Center
    $alignment.LineAlignment = [System.Drawing.StringAlignment]::Center

    try {
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $graphics.FillRectangle($background, $bounds)

        $iconSize = if ($Landscape) { $height * 0.30 } else { $width * 0.40 }
        $iconTop = if ($Landscape) { ($height - $iconSize) / 2 } else { ($height - $iconSize) * 0.38 }
        $iconLeft = ($width - $iconSize) / 2
        $label = [System.Drawing.RectangleF]::new(0, $iconTop + $iconSize, $width, $fontSize * 2.4)
        if ($Landscape) {
            $textWidth = $graphics.MeasureString($wordmark, $font).Width
            $gap = $height * 0.12
            $iconLeft = ($width - $iconSize - $gap - $textWidth) / 2
            $label = [System.Drawing.RectangleF]::new($iconLeft + $iconSize + $gap, 0, $textWidth, $height)
        }

        $iconBounds = [System.Drawing.RectangleF]::new($iconLeft, $iconTop, $iconSize, $iconSize)
        $graphics.DrawImage($Icon, $iconBounds)
        $graphics.DrawString($wordmark, $font, [System.Drawing.Brushes]::White, $label, $alignment)
        $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $alignment.Dispose()
        $font.Dispose()
        $background.Dispose()
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

$icon = [System.Drawing.Image]::FromFile($iconPath)
try {
    if (-not $PosterOnly) {
        foreach ($directory in @($assets, (Join-Path $assets 'Brand'))) {
            Get-ChildItem -LiteralPath $directory -File -Filter '*.png' |
                Where-Object Name -Match '^(SplashScreen|Wide310x150Logo)\.scale-\d+\.png$' |
                ForEach-Object { Write-BrandArtwork -Path $_.FullName -Icon $icon -Landscape }
        }

        foreach ($name in @(
            'box-art-1080x1080.png', 'box-art.png', 'brand-key-art.png',
            'branded-key-art-584x800.png', 'poster.png'
        )) {
            Write-BrandArtwork -Path (Join-Path $store $name) -Icon $icon
        }
    }

    $posterIconPath = Join-Path $assets 'Brand/LargeTile.scale-400.png'
    $posterIcon = [System.Drawing.Image]::FromFile($posterIconPath)
    try {
        Write-BrandArtwork -Path (Join-Path $store 'poster-720x1080.png') -Icon $posterIcon -Width 720 -Height 1080
        Write-BrandArtwork -Path (Join-Path $store 'poster-1440x2160.png') -Icon $posterIcon -Width 1440 -Height 2160
    }
    finally {
        $posterIcon.Dispose()
    }
}
finally {
    $icon.Dispose()
}
