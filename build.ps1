param([switch]$Test)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The Windows .NET Framework C# compiler is required.'
}
$output = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$exe = Join-Path $output 'RipSort.exe'
$icon = Join-Path $PSScriptRoot 'assets\DiscLogo.ico'
$logo = Join-Path $PSScriptRoot 'assets\DiscLogoSmall.png'
$source = Join-Path $PSScriptRoot 'RipSort.cs'
& $compiler /nologo /codepage:65001 /target:winexe /optimize+ "/out:$exe" "/win32icon:$icon" `
    "/resource:$logo,DiscLogo" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
    /reference:Microsoft.CSharp.dll /reference:System.Xml.Linq.dll $source
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }
if ($Test) {
    $process = Start-Process -FilePath $exe -ArgumentList '--self-test' -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Self-test failed with exit code $($process.ExitCode)." }
}
Write-Output $exe
