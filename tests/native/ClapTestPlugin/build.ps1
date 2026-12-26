# Builds the synthetic CLAP test plugin into tests/native/ClapTestPlugin/build/clap_test_plugin.clap.
# Optional: the .NET tests skip with a clear reason when the binary is absent. Skips (exit 0) on
# machines without CMake or a C compiler.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$build = Join-Path $root 'build'

$cmake = Get-Command cmake -ErrorAction SilentlyContinue
if (-not $cmake) {
    Write-Host 'cmake not found; skipping synthetic CLAP test plugin build.'
    exit 0
}

try {
    & $cmake.Source -S $root -B $build
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "cmake configure failed (exit $LASTEXITCODE); skipping synthetic CLAP test plugin build."
        exit 0
    }

    & $cmake.Source --build $build --config Release
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "cmake build failed (exit $LASTEXITCODE); skipping synthetic CLAP test plugin build."
        exit 0
    }
}
catch {
    Write-Warning ('synthetic CLAP test plugin build skipped: ' + $_.Exception.Message)
    exit 0
}

$output = Join-Path $build 'clap_test_plugin.clap'
if (Test-Path $output) {
    Write-Host "built $output"
}
else {
    Write-Warning "plugin binary was not produced under $build"
}
