param([Parameter(Mandatory=$true)][string]$Path)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
# 与侧栏相同的三道无线信号标志，打入 EXE 的原生资源。
$bitmap=[Drawing.Bitmap]::new(256,256)
$g=[Drawing.Graphics]::FromImage($bitmap)
$tile=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#3069E0'))
$mark=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#FFFFFF'))
$pen=[Drawing.Pen]::new($mark,20.0)
$square=[Drawing.Drawing2D.GraphicsPath]::new()
$stream=[IO.MemoryStream]::new()
try {
    $g.SmoothingMode=[Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $square.AddArc(0,0,104,104,180,90)
    $square.AddArc(152,0,104,104,270,90)
    $square.AddArc(152,152,104,104,0,90)
    $square.AddArc(0,152,104,104,90,90)
    $square.CloseFigure()
    $g.FillPath($tile,$square)
    $pen.StartCap=$pen.EndCap=[Drawing.Drawing2D.LineCap]::Round
    foreach($i in 0,1,2){
        $x=55+41*$i
        $y=51+41*$i
        $r=48-10*$i
        $g.DrawLine($pen,$x,195,$x,($y+$r))
        $g.DrawArc($pen,$x,$y,(2*$r),(2*$r),180,90)
        $g.DrawLine($pen,($x+$r),$y,(126+33*$i),$y)
    }
    $g.FillEllipse($mark,174,174,37,37)
    $bitmap.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
    $writer=[IO.BinaryWriter]::new([IO.File]::Create($Path))
    try {
        $writer.Write([byte[]]@(0,0,1,0,1,0,0,0,0,0,1,0,32,0))
        $writer.Write([int]$stream.Length)
        $writer.Write([int]22)
        $writer.Write($stream.ToArray())
    } finally { $writer.Dispose() }
} finally {
    foreach($item in @($stream,$square,$pen,$tile,$mark,$g,$bitmap)){ $item.Dispose() }
}
