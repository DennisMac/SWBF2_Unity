param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [string]$UnityVersion = "6000.3.11f1",
    [string]$AndroidPlatform = "android-29",
    [switch]$Clean
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$SubmoduleDir = Join-Path $RepoRoot "Native\LibSWBF2"
$BuildDir = Join-Path $RepoRoot "Native\build-android-arm64"
$PatchFile = Join-Path $PSScriptRoot "libswbf2-msvc.patch"
$DestDir = Join-Path $RepoRoot "UnityProject\Assets\Plugins\Android\arm64-v8a"

if (-not (Test-Path (Join-Path $SubmoduleDir "CMakeLists.txt"))) {
    throw "LibSWBF2 submodule not initialized. Run: git submodule update --init --recursive"
}

# 1. Locate Android NDK (ANDROID_NDK_ROOT or Unity Hub's bundled AndroidPlayer NDK)
$ndk = $env:ANDROID_NDK_ROOT
if (-not $ndk -or -not (Test-Path (Join-Path $ndk "build\cmake\android.toolchain.cmake"))) {
    $unityNdk = "C:\Program Files\Unity\Hub\Editor\$UnityVersion\Editor\Data\PlaybackEngines\AndroidPlayer\NDK"
    if (Test-Path (Join-Path $unityNdk "build\cmake\android.toolchain.cmake")) {
        $ndk = $unityNdk
    } else {
        $found = Get-ChildItem "C:\Program Files\Unity\Hub\Editor" -Directory -ErrorAction SilentlyContinue |
            ForEach-Object { Join-Path $_.FullName "Editor\Data\PlaybackEngines\AndroidPlayer\NDK" } |
            Where-Object { Test-Path (Join-Path $_ "build\cmake\android.toolchain.cmake") } |
            Select-Object -Last 1
        $ndk = $found
    }
}
if (-not $ndk -or -not (Test-Path (Join-Path $ndk "build\cmake\android.toolchain.cmake"))) {
    throw "Android NDK not found. Install Android Build Support (NDK) in Unity Hub or set ANDROID_NDK_ROOT."
}

# 2. Locate CMake & Ninja (prefer VS 2022 CMake 3.x for full NDK toolchain compatibility, else PATH / vswhere)
$vs2022Cmake = "C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe"
$vs2022Ninja = "C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe"
$cmake = if (Test-Path $vs2022Cmake) { $vs2022Cmake } else { Get-Command cmake -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source }
$ninja = if (Test-Path $vs2022Ninja) { $vs2022Ninja } else { Get-Command ninja -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source }
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if ((-not $cmake -or -not $ninja) -and (Test-Path $vswhere)) {
    if (-not $cmake) {
        $cmake = & $vswhere -latest -find "Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe" | Select-Object -First 1
    }
    if (-not $ninja) {
        $ninja = & $vswhere -latest -find "Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe" | Select-Object -First 1
    }
}
if (-not $cmake -or -not (Test-Path $cmake)) {
    throw "CMake not found on PATH or inside Visual Studio."
}
if (-not $ninja -or -not (Test-Path $ninja)) {
    throw "Ninja not found on PATH or inside Visual Studio."
}

if ($Clean -and (Test-Path $BuildDir)) {
    Write-Host "Cleaning $BuildDir..."
    Remove-Item -Recurse -Force $BuildDir
}

# 3. Temporarily apply C++20 / Android patch if needed, and always leave Native/LibSWBF2 clean afterward
$appliedPatch = $false
if (Test-Path $PatchFile) {
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $null = & git -C $SubmoduleDir apply --reverse --check $PatchFile 2>&1
    $alreadyApplied = ($LASTEXITCODE -eq 0)
    $ErrorActionPreference = $prevEap

    if (-not $alreadyApplied) {
        Write-Host "Applying C++20 & Android Logger patch to Native/LibSWBF2..."
        $prevEap = $ErrorActionPreference
        $ErrorActionPreference = "Continue"
        & git -C $SubmoduleDir apply $PatchFile 2>&1 | Out-Null
        $applyCode = $LASTEXITCODE
        $ErrorActionPreference = $prevEap
        if ($applyCode -ne 0) { throw "Failed to apply $PatchFile (exit $applyCode)" }
        $appliedPatch = $true
    }
}

try {
    $toolchain = Join-Path $ndk "build\cmake\android.toolchain.cmake"
    Write-Host "Configuring LibSWBF2 ($Configuration, Android arm64-v8a, $AndroidPlatform)..."
    Write-Host "  NDK:   $ndk"
    Write-Host "  CMake: $cmake"
    Write-Host "  Ninja: $ninja"

    # --driver-mode=g++ works around Windows 8.3 short paths turning clang++.exe into CLANG_~1.EXE during linking
    $cmakeArgs = @(
        "-S", "$SubmoduleDir",
        "-B", "$BuildDir",
        "-G", "Ninja",
        "-DCMAKE_MAKE_PROGRAM=$ninja",
        "-DCMAKE_TOOLCHAIN_FILE=$toolchain",
        "-DANDROID_ABI=arm64-v8a",
        "-DANDROID_PLATFORM=$AndroidPlatform",
        "-DANDROID_STL=c++_static",
        "-DCMAKE_BUILD_TYPE=$Configuration",
        "-DCMAKE_SHARED_LINKER_FLAGS=--driver-mode=g++"
    )
    & $cmake @cmakeArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    Write-Host "Building LibSWBF2 ($Configuration, Android arm64-v8a)..."
    & $cmake --build $BuildDir --target LibSWBF2 --parallel
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $BuiltSo = Join-Path $BuildDir "libSWBF2.so"
    if (-not (Test-Path $BuiltSo)) {
        throw "Expected output library not found at $BuiltSo"
    }

    New-Item -ItemType Directory -Force -Path $DestDir | Out-Null
    $DestSo = Join-Path $DestDir "libSWBF2.so"
    Copy-Item -Path $BuiltSo -Destination $DestSo -Force

    # Strip unneeded debug symbols on Release builds so APK stays lean (~3.3 MB vs ~42 MB)
    $llvmStrip = Join-Path $ndk "toolchains\llvm\prebuilt\windows-x86_64\bin\llvm-strip.exe"
    if ($Configuration -eq "Release" -and (Test-Path $llvmStrip)) {
        & $llvmStrip --strip-unneeded $DestSo
        if ($LASTEXITCODE -ne 0) { Write-Warning "llvm-strip returned exit code $LASTEXITCODE" }
    }

    $sizeMb = (Get-Item $DestSo).Length / 1MB
    Write-Host ("Copied libSWBF2.so ({0:N2} MB) -> {1}" -f $sizeMb, $DestSo)
}
finally {
    if ($appliedPatch) {
        Write-Host "Restoring clean Native/LibSWBF2 submodule working tree..."
        git -C $SubmoduleDir checkout -- .
    }
}
