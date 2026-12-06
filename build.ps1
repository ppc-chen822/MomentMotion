param([string] $OutputPath = (Join-Path $PSScriptRoot 'MotionPhoto.exe'))

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw '.NET Framework 4.x C# compiler was not found.'
}

$sources = @('MotionPhotoApp.cs', 'MotionPhotoConverter.cs', 'MotionPhotoMp4.cs', 'InterfaceFonts.cs', 'BrandResources.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$regular = Join-Path $PSScriptRoot 'fonts\AlibabaPuHuiTi-3-55-RegularL3.ttf'
$medium = Join-Path $PSScriptRoot 'fonts\AlibabaPuHuiTi-3-65-Medium.ttf'
$icon = Join-Path $PSScriptRoot 'branding\momentmotion.ico'
$mark = Join-Path $PSScriptRoot 'branding\momentmotion-mark.png'
$qr = Join-Path $PSScriptRoot 'branding\wechat-qr.jpg'
$cscArgs = @('/nologo', '/codepage:65001', '/target:winexe', '/optimize+', "/out:$OutputPath",
    '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll',
    '/reference:System.Web.Extensions.dll', '/reference:System.Xml.Linq.dll',
    "/resource:$regular,MotionPhoto.Fonts.Regular", "/resource:$medium,MotionPhoto.Fonts.Medium")
if (Test-Path -LiteralPath $icon) { $cscArgs += "/win32icon:$icon" }
if (Test-Path -LiteralPath $mark) { $cscArgs += "/resource:$mark,MotionPhoto.Branding.Mark" }
if (Test-Path -LiteralPath $qr) { $cscArgs += "/resource:$qr,MotionPhoto.Branding.Qr" }
& $compiler @cscArgs @sources
if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)." }
Write-Output $OutputPath
