param([switch]$Test, [switch]$Eval, [switch]$Dev, [switch]$Desktop)

$ErrorActionPreference = 'Stop'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'The .NET 10 SDK is required: https://dotnet.microsoft.com/download'
}
$project = Join-Path $PSScriptRoot 'RipSort.csproj'
$check = Join-Path $PSScriptRoot 'Check\RipSort.Check.csproj'
$desktopProject = Join-Path $PSScriptRoot 'Desktop\RipSort.Desktop.csproj'
$output = Join-Path $PSScriptRoot 'bin'

# Release build: one self-contained exe that needs no .NET install.
& dotnet publish $project -nologo -c Release -r win-x64 --self-contained -o $output `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }
$exe = Join-Path $output 'RipSort.exe'
# The checks run RipSort.Core in a console app, which also runs on macOS and Linux.
if ($Test) {
    & dotnet run --project $check -c Release -- --self-test
    if ($LASTEXITCODE -ne 0) { throw "Self-test failed with exit code $LASTEXITCODE." }
}
if ($Eval) {
    & dotnet run --project $check -c Release -- --eval (Join-Path $PSScriptRoot 'tests\cases')
    if ($LASTEXITCODE -ne 0) { throw "Eval failed with exit code $LASTEXITCODE." }
}
if ($Dev) {
    # A build that also saves each rip as a test case (next to the rip folder) for tests\cases.
    # It is for this machine only, so it uses the installed .NET runtime.
    & dotnet publish $project -nologo -c Release -r win-x64 --no-self-contained -o $output `
        -p:PublishSingleFile=true -p:Flavor=Dev
    if ($LASTEXITCODE -ne 0) { throw "Dev build failed with exit code $LASTEXITCODE." }
    Write-Output (Join-Path $output 'RipSortDev.exe')
    # The same for the Avalonia app.
    $desktopOutput = Join-Path $output 'desktop'
    & dotnet publish $desktopProject -nologo -c Release -r win-x64 --no-self-contained -o $desktopOutput `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Flavor=Dev
    if ($LASTEXITCODE -ne 0) { throw "Desktop dev build failed with exit code $LASTEXITCODE." }
    Write-Output (Join-Path $desktopOutput 'RipSortDev.exe')
}
if ($Desktop) {
    # The Avalonia app, the one that also runs on macOS. Packaging it for the Mac is the next phase.
    $desktopOutput = Join-Path $output 'desktop'
    & dotnet publish $desktopProject -nologo -c Release -r win-x64 --self-contained -o $desktopOutput -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
    if ($LASTEXITCODE -ne 0) { throw "Desktop build failed with exit code $LASTEXITCODE." }
    Write-Output (Join-Path $desktopOutput 'RipSort.exe')
}
Write-Output $exe
