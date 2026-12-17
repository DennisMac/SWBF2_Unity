param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$SubmoduleDir = Join-Path $RepoRoot "Native\LibSWBF2"
$BuildDir = Join-Path $SubmoduleDir "build"
$PatchFile = Join-Path $PSScriptRoot "libswbf2-msvc.patch"
$DestDir = Join-Path $RepoRoot "UnityProject\Assets\Plugins\x86_64"

if (-not (Test-Path (Join-Path $SubmoduleDir "CMakeLists.txt"))) {
    throw "LibSWBF2 submodule not initialized. Run: git submodule update --init --recursive"
}

# Locate CMake (PATH or bundled with Visual Studio)
$cmake = Get-Command cmake -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $cmake) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $cmake = & $vswhere -latest -find "Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe" | Select-Object -First 1
    }
}
if (-not $cmake -or -not (Test-Path $cmake)) {
    throw "CMake not found on PATH or inside Visual Studio."
}

# Apply MSVC C++20 include patch idempotently if needed
if (Test-Path $PatchFile) {
    $check = git -C $SubmoduleDir apply --reverse --check $PatchFile 2>$null
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Applying MSVC include patch to Native/LibSWBF2..."
        git -C $SubmoduleDir apply $PatchFile
    }
}

Write-Host "Configuring LibSWBF2 ($Configuration, x64)..."
& $cmake -S $SubmoduleDir -B $BuildDir -G "Visual Studio 17 2022" -A x64
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Building LibSWBF2 ($Configuration, x64)..."
& $cmake --build $BuildDir --target LibSWBF2 --config $Configuration --parallel
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$BuiltDll = Join-Path $BuildDir "$Configuration\LibSWBF2.dll"
if (-not (Test-Path $BuiltDll)) {
    throw "Expected output DLL not found at $BuiltDll"
}

New-Item -ItemType Directory -Force -Path $DestDir | Out-Null
Copy-Item -Path $BuiltDll -Destination (Join-Path $DestDir "LibSWBF2.dll") -Force
Write-Host "Copied LibSWBF2.dll -> $DestDir\LibSWBF2.dll"
