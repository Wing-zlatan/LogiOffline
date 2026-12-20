param([Parameter(Mandatory=$true)][string]$Path)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore,PresentationFramework,WindowsBase,System.Drawing
# 从同一个矢量图形生成侧栏和 Windows 图标，避免小尺寸从大图缩放变糊。
$file=[IO.File]::OpenRead((Join-Path $PSScriptRoot 'Main.xaml'))
try { $window=[Windows.Markup.XamlReader]::Load($file) } finally { $file.Dispose() }
$mark=$window.FindResource('AppMark')
$sizes=16,24,32,48,256
$frames=foreach($size in $sizes){
    $visual=[Windows.Media.DrawingVisual]::new()
    $context=$visual.RenderOpen()
    try { $context.DrawImage($mark,[Windows.Rect]::new(0,0,$size,$size)) } finally { $context.Close() }
    $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    # 保留透明通道，使用系统 GDI+ 的 PNG 编码以减小内嵌图标体积。
    $format=[Drawing.Imaging.PixelFormat]::Format32bppPArgb
    $image=[Drawing.Bitmap]::new($size,$size,$format)
    $stream=[IO.MemoryStream]::new()
    try {
        $data=$image.LockBits([Drawing.Rectangle]::new(0,0,$size,$size),[Drawing.Imaging.ImageLockMode]::WriteOnly,$format)
        try {
            $bitmap.CopyPixels([Windows.Int32Rect]::Empty,$data.Scan0,($size*$data.Stride),$data.Stride)
        } finally { $image.UnlockBits($data) }
        $image.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
        [pscustomobject]@{Size=$size;Bytes=$stream.ToArray()}
    } finally { $stream.Dispose(); $image.Dispose() }
}
$writer=[IO.BinaryWriter]::new([IO.File]::Create($Path))
try {
    $writer.Write([byte[]]@(0,0,1,0,$frames.Count,0))
    $offset=6+16*$frames.Count
    foreach($frame in $frames){
        $edge=$frame.Size -band 255
        $writer.Write([byte[]]@($edge,$edge,0,0,1,0,32,0))
        $writer.Write([int]$frame.Bytes.Length)
        $writer.Write([int]$offset)
        $offset+=$frame.Bytes.Length
    }
    foreach($frame in $frames){ $writer.Write([byte[]]$frame.Bytes) }
} finally { $writer.Dispose() }
