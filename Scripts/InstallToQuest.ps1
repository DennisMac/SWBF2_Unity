param(
    [string]$ApkPath = "",
    [string]$UnityVersion = "6000.3.11f1",
    [string]$PackageId = "com.ClassicFrontVR.ClassicFrontVR",
    [string[]]$Maps = @(),
    [switch]$AllMaps,
    [switch]$SkipApk,
    [switch]$SkipData,
    [switch]$SkipAudio,
    [switch]$ForcePush,
    [switch]$Launch
)

$ErrorActionPreference = "Stop"
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")

# 1. Locate ADB (PATH or Unity Hub's bundled AndroidPlayer platform-tools)
$adb = Get-Command adb -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $adb) {
    $unityAdb = "C:\Program Files\Unity\Hub\Editor\$UnityVersion\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe"
    if (Test-Path $unityAdb) {
        $adb = $unityAdb
    } else {
        $adb = Get-ChildItem "C:\Program Files\Unity\Hub\Editor" -Directory -ErrorAction SilentlyContinue |
            ForEach-Object { Join-Path $_.FullName "Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe" } |
            Where-Object { Test-Path $_ } |
            Select-Object -Last 1
    }
}
if (-not $adb -or -not (Test-Path $adb)) {
    throw "adb.exe not found on PATH or in Unity Android Build Support."
}

# 2. Verify connected & authorized Meta Quest device
$devicesRaw = & $adb devices
$authorized = $devicesRaw | Where-Object { $_ -match "^\S+\s+device$" }
if (-not $authorized) {
    Write-Host ($devicesRaw -join "`n")
    throw "No authorized Android / Meta Quest device found. Connect your Quest via USB, enable Developer Mode, and accept the USB Debugging prompt inside the headset."
}
Write-Host "Using ADB: $adb"
Write-Host "Connected Quest: $($authorized -join ', ')"

# 3. Install APK (if present and not skipped)
if (-not $SkipApk) {
    if ([string]::IsNullOrWhiteSpace($ApkPath)) {
        $ApkPath = Join-Path $RepoRoot "Builds\Quest\ClassicFrontVR.apk"
    }
    if (Test-Path $ApkPath) {
        $apkMb = (Get-Item $ApkPath).Length / 1MB
        Write-Host ("Installing APK ({0:N1} MB): {1}" -f $apkMb, $ApkPath)
        & $adb install -r -g "$ApkPath"
        if ($LASTEXITCODE -ne 0) { throw "adb install failed with exit code $LASTEXITCODE" }
        Write-Host "APK installed successfully."
    } else {
        Write-Warning "APK not found at $ApkPath. Skipping APK install (build it in Unity via 'SWBF2 VR -> Build Quest APK', or pass -ApkPath)."
    }
}

# 4. Push retail SWBF2 (2005) .lvl files to Quest app-private external storage (no Android storage permissions required)
if (-not $SkipData) {
    $configPath = Join-Path $RepoRoot "local_config.json"
    if (-not (Test-Path $configPath)) {
        throw "local_config.json not found at $configPath. Create it from local_config.example.json first."
    }
    $localCfg = Get-Content $configPath -Raw | ConvertFrom-Json
    $lvlRoot = Join-Path $localCfg.gameInstallPath "GameData\data\_lvl_pc"
    if (-not (Test-Path $lvlRoot)) {
        throw "SWBF2 _lvl_pc directory not found at: $lvlRoot"
    }

    $questAppFiles = "/sdcard/Android/data/$PackageId/files"
    $questLvlRoot = "$questAppFiles/GameData/data/_lvl_pc"

    # Base files required by ClassicFrontVR (all 4 factions: Republic, CIS, Rebels, Empire + animations + authentic SFX & music)
    $relativeFiles = New-Object System.Collections.Generic.List[string]
    $baseList = @(
        "core.lvl",
        "common.lvl",
        "ingame.lvl",
        "side/imp.lvl",
        "side/rep.lvl",
        "side/all.lvl",
        "side/cis.lvl"
    )
    if (-not $SkipAudio) {
        $baseList += @(
            "sound/common.bnk",
            "sound/shell.lvl"
        )
    }
    foreach ($baseFile in $baseList) {
        $relativeFiles.Add($baseFile)
    }

    # Select maps to push
    $selectedMaps = New-Object System.Collections.Generic.List[string]
    if ($Maps.Count -gt 0) {
        foreach ($m in $Maps) { $selectedMaps.Add(($m -replace "\\", "/")) }
    } elseif ($AllMaps) {
        $ignoredDirs = @("COMMON", "Shell", "fpm", "load", "movies", "side", "sound", "Test")
        $mapDirs = Get-ChildItem $lvlRoot -Directory | Where-Object { $ignoredDirs -notcontains $_.Name }
        foreach ($dir in $mapDirs) {
            $lvlFiles = Get-ChildItem $dir.FullName -Filter "*.lvl" | Where-Object { $_.Name -notmatch "sky" }
            foreach ($f in $lvlFiles) {
                $selectedMaps.Add("$($dir.Name)/$($f.Name)")
            }
        }
    } else {
        # Curated starter pack of 8 iconic SWBF2 maps (pass -AllMaps for all 29 maps)
        $starterMaps = @(
            "tat/tat2.lvl", # Mos Eisley
            "kam/kam1.lvl", # Kamino
            "kas/kas2.lvl", # Kashyyyk
            "cor/cor1.lvl", # Coruscant: Jedi Temple
            "end/end1.lvl", # Endor
            "hot/hot1.lvl", # Hoth
            "nab/nab2.lvl", # Naboo: Theed
            "dea/dea1.lvl"  # Death Star
        )
        foreach ($m in $starterMaps) { $selectedMaps.Add($m) }
    }

    $planetSoundAdded = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($m in $selectedMaps) {
        $relativeFiles.Add($m)
        if (-not $SkipAudio) {
            $slashIdx = $m.IndexOf('/')
            if ($slashIdx -gt 0) {
                $planet = $m.Substring(0, $slashIdx).ToLowerInvariant()
                $planetSoundRel = "sound/$planet.lvl"
                if ($planetSoundAdded.Add($planetSoundRel) -and (Test-Path (Join-Path $lvlRoot ($planetSoundRel -replace "/", "\")))) {
                    $relativeFiles.Add($planetSoundRel)
                }
            }
        }
    }

    # Ensure remote base directories exist
    $remoteDirs = New-Object System.Collections.Generic.HashSet[string]
    $null = $remoteDirs.Add($questLvlRoot)
    foreach ($rel in $relativeFiles) {
        $slashIdx = $rel.LastIndexOf('/')
        if ($slashIdx -gt 0) {
            $subDir = $rel.Substring(0, $slashIdx)
            $null = $remoteDirs.Add("$questLvlRoot/$subDir")
        }
    }
    $mkdirCmd = "mkdir -p " + (($remoteDirs | ForEach-Object { "'$_'" }) -join " ")
    & $adb shell $mkdirCmd
    if ($LASTEXITCODE -ne 0) { throw "Failed to create Quest directories under $questLvlRoot" }

    # Push files (skipping any file already on Quest with matching byte size unless -ForcePush)
    $pushed = 0
    $skipped = 0
    $total = $relativeFiles.Count
    $index = 0
    foreach ($rel in $relativeFiles) {
        $index++
        $localPath = Join-Path $lvlRoot ($rel -replace "/", "\")
        if (-not (Test-Path $localPath)) {
            Write-Warning "[$index/$total] Missing locally, skipping: $rel"
            continue
        }

        $localSize = (Get-Item $localPath).Length
        $remotePath = "$questLvlRoot/$rel"

        if (-not $ForcePush) {
            $remoteSizeRaw = (& $adb shell "stat -c %s '$remotePath' 2>/dev/null") -join ""
            $remoteSize = 0L
            if ([long]::TryParse($remoteSizeRaw.Trim(), [ref]$remoteSize) -and $remoteSize -eq $localSize) {
                $skipped++
                Write-Host ("[{0}/{1}] Up-to-date (skip): {2} ({3:N1} MB)" -f $index, $total, $rel, ($localSize / 1MB))
                continue
            }
        }

        Write-Host ("[{0}/{1}] Pushing: {2} ({3:N1} MB)..." -f $index, $total, $rel, ($localSize / 1MB))
        & $adb push "$localPath" "$remotePath"
        if ($LASTEXITCODE -ne 0) { throw "adb push failed for $rel" }
        $pushed++
    }

    # Write Quest local_config.json pointing to the Quest app files root
    $defaultMap = if ($localCfg.defaultMapLvl) { $localCfg.defaultMapLvl } else { "tat/tat2.lvl" }
    $questConfigObj = [ordered]@{
        gameInstallPath     = $questAppFiles
        defaultMapLvl       = $defaultMap
        loadCollisionMeshes = $true
        enableVrRig         = $true
    }
    $tmpCfg = Join-Path $env:TEMP "classicfrontvr_quest_local_config.json"
    $questConfigObj | ConvertTo-Json | Set-Content -Path $tmpCfg -Encoding UTF8
    & $adb push "$tmpCfg" "$questAppFiles/local_config.json"
    Remove-Item -Force $tmpCfg -ErrorAction SilentlyContinue

    Write-Host "SWBF2 data sync complete: $pushed pushed, $skipped already up-to-date."
}

if ($Launch) {
    Write-Host "Launching $PackageId on Meta Quest..."
    & $adb shell "am start -n $PackageId/com.unity3d.player.UnityPlayerGameActivity" 2>$null
    if ($LASTEXITCODE -ne 0) {
        & $adb shell "monkey -p $PackageId -c android.intent.category.LAUNCHER 1"
    }
}

Write-Host "Done! On your Quest, open App Library -> Unknown Sources -> ClassicFrontVR."
