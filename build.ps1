param([switch]$Test, [switch]$Eval, [switch]$Dev)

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
$common = @('/nologo', '/codepage:65001', '/optimize+', "/win32icon:$icon", "/resource:$logo,DiscLogo",
    '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll', '/reference:Microsoft.CSharp.dll',
    '/reference:System.Xml.Linq.dll')
& $compiler @common /target:winexe "/out:$exe" $source
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }
if ($Test) {
    $process = Start-Process -FilePath $exe -ArgumentList '--self-test' -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Self-test failed with exit code $($process.ExitCode)." }
}
if ($Eval) {
    # A console build of the same source, so the report prints to this window.
    $evalExe = Join-Path $output 'RipSortEval.exe'
    & $compiler @common /target:exe "/out:$evalExe" $source
    if ($LASTEXITCODE -ne 0) { throw "Eval build failed with exit code $LASTEXITCODE." }
    & $evalExe --eval (Join-Path $PSScriptRoot 'tests\cases')
    if ($LASTEXITCODE -ne 0) { throw "Eval failed with exit code $LASTEXITCODE." }
}
if ($Dev) {
    # A build that also saves each rip as a test case (next to the rip folder) for tests\cases.
    $devExe = Join-Path $output 'RipSortDev.exe'
    & $compiler @common /define:DEV /target:winexe "/out:$devExe" $source
    if ($LASTEXITCODE -ne 0) { throw "Dev build failed with exit code $LASTEXITCODE." }
    Write-Output $devExe
}
Write-Output $exe
