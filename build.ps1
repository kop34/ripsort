param([switch]$Test, [switch]$Eval, [switch]$Dev)

$ErrorActionPreference = 'Stop'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'The .NET 10 SDK is required: https://dotnet.microsoft.com/download'
}
$project = Join-Path $PSScriptRoot 'RipSort.csproj'
$output = Join-Path $PSScriptRoot 'bin'

# Release build: one self-contained exe that needs no .NET install.
& dotnet publish $project -nologo -c Release -r win-x64 --self-contained -o $output `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }
$exe = Join-Path $output 'RipSort.exe'
if ($Test) {
    $process = Start-Process -FilePath $exe -ArgumentList '--self-test' -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Self-test failed with exit code $($process.ExitCode)." }
}
# Eval and Dev builds are for this machine only, so they use the installed .NET runtime.
$local = @('-nologo', '-c', 'Release', '-r', 'win-x64', '--no-self-contained', '-o', $output, '-p:PublishSingleFile=true')
if ($Eval) {
    # A console build of the same source, so the report prints to this window.
    & dotnet publish $project @local -p:Flavor=Eval
    if ($LASTEXITCODE -ne 0) { throw "Eval build failed with exit code $LASTEXITCODE." }
    & (Join-Path $output 'RipSortEval.exe') --eval (Join-Path $PSScriptRoot 'tests\cases')
    if ($LASTEXITCODE -ne 0) { throw "Eval failed with exit code $LASTEXITCODE." }
}
if ($Dev) {
    # A build that also saves each rip as a test case (next to the rip folder) for tests\cases.
    & dotnet publish $project @local -p:Flavor=Dev
    if ($LASTEXITCODE -ne 0) { throw "Dev build failed with exit code $LASTEXITCODE." }
    Write-Output (Join-Path $output 'RipSortDev.exe')
}
Write-Output $exe
