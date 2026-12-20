param([Parameter(Mandatory=$true)][string]$OutputDir,[switch]$Test)
$ErrorActionPreference='Stop'
$compiler=Join-Path $([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
if(!(Test-Path -LiteralPath $compiler)){throw '需要本地 VS 2022 Build Tools 的 C# 编译器。'}
$dest=[IO.Directory]::CreateDirectory($OutputDir).FullName
$refs=@('mscorlib','System','System.Core','System.Xml','System.Xaml','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework') | ForEach-Object { "/reference:$fx\$_.dll" }
$files=@(Get-ChildItem -LiteralPath "$PSScriptRoot\src" -Filter '*.cs' -File | ForEach-Object FullName)
$argsList=@('/nologo','/nostdlib+','/noconfig','/optimize+','/deterministic+','/platform:x64','/langversion:latest','/codepage:65001','/warn:4','/warnaserror+') + $refs
# 内嵌压缩后的 XAML，保持桌面交付仅一个 EXE。
$resource=Join-Path $dest 'Main.xaml.gz'
$stream=[IO.File]::Create($resource)
try {
    $zip=[IO.Compression.GZipStream]::new($stream,[IO.Compression.CompressionLevel]::Optimal)
    try {
        $xaml=[IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'src\Main.xaml'))
        $zip.Write($xaml,0,$xaml.Length)
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
$argsList+="/resource:$resource,Main.xaml.gz"
if($Test){
    $files+=@(Get-ChildItem -LiteralPath "$PSScriptRoot\tests" -Filter '*.cs' | ForEach-Object FullName)
    $argsList+=@('/target:exe','/main:LogiOffline.HardwareChecks',"/out:$dest\HardwareChecks.exe")
}else{
    & "$PSScriptRoot\src\Build-Icon.ps1" -Path "$dest\LogiOffline.ico"
    $argsList+=@("/win32icon:$dest\LogiOffline.ico","/win32manifest:$PSScriptRoot\src\App.manifest",'/target:winexe','/main:LogiOffline.Program',"/out:$dest\LogiOffline.exe")
}
& $compiler @argsList @files
if($LASTEXITCODE -ne 0){throw "编译失败 $LASTEXITCODE"}
