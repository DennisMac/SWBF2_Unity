# BF2XR (Unity 6 LTS + URP + OpenXR)

A clean, VR-first Unity 6.3 LTS (`6000.3.11f1`) project that loads retail **Star Wars: Battlefront II (Classic, 2005)** `.lvl` maps at runtime using [`LibSWBF2`](https://github.com/Ben1138/LibSWBF2) and renders them with **URP** and **OpenXR** (Single Pass Instanced stereo).

> **Bring Your Own Game (BYOG):** No original game assets, `.lvl` files, textures, models, or audio are included in this repository. Point `local_config.json` to your own legally owned PC installation of *Star Wars: Battlefront II (2005)*.

---

## Project Layout

* `Native/LibSWBF2/` — Git submodule (`Ben1138/LibSWBF2`, GPL-3.0) for reading SWBF2 `.lvl` containers
* `Scripts/BuildLibsWin.ps1` — Builds 64-bit `LibSWBF2.dll` (Visual Studio 2022 CMake) into `UnityProject/Assets/Plugins/x86_64/`
* `Scripts/BuildLibsAndroid.ps1` — Cross-compiles `arm64-v8a` `libSWBF2.so` (Unity Android NDK + Ninja) into `UnityProject/Assets/Plugins/Android/arm64-v8a/`
* `Scripts/InstallToQuest.ps1` — Sideloads `BF2XR.apk` and pushes your retail SWBF2 `.lvl` files to a connected Meta Quest via ADB
* `Scripts/libswbf2-msvc.patch` — Minimal MSVC / C++20 include fix applied automatically by the build scripts
* `UnityProject/` — Unity 6.3 LTS URP + OpenXR + XR Interaction Toolkit project
  * `Assets/SWBF2Loader/` — Direct P/Invoke wrapper (`LibSWBF2Native.cs`) + URP Texture, Mesh, Terrain, and World importers
  * `Assets/Shaders/SWBF2TerrainURP.shader` — Stereo-safe (Single Pass Instanced) URP terrain shader supporting up to 16 blended layers
  * `Assets/VRCore/` — `VRPlayerRig` (OpenXR smooth locomotion + snap turn, plus WASD + right-click mouse-look desktop fallback) and `WorldBootstrapper`
  * `Assets/Editor/ProjectSetupTool.cs` — Generates VR URP pipeline assets and `Assets/Scenes/MainVR.unity`
* `local_config.json` *(gitignored)* — Local SWBF2 install path and default map `.lvl` (see `local_config.example.json`)

---

## Quick Start (Windows)

1. **Build & copy `LibSWBF2.dll`:**
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Scripts\BuildLibsWin.ps1
   ```
2. **Configure your SWBF2 (2005) install path:**
   Copy `local_config.example.json` to `local_config.json` and set `gameInstallPath` (the folder containing `GameData\data\_lvl_pc\`).
3. **Open `UnityProject` in Unity `6000.3.11f1` (Unity 6.3 LTS):**
   * Enable OpenXR in **Edit → Project Settings → XR Plug-in Management → Windows → OpenXR** (set Render Mode to **Single Pass Instanced** and add your controller interaction profile, e.g., Oculus Touch / Valve Index).
   * Open `Assets/Scenes/MainVR.unity` and press **Play**.
4. **Controls:**
   * **VR Headset:**
     * **Left Thumbstick:** Move (click to sprint)
     * **Right `A` / Right Stick Click:** Jump (or **Force Jump** high-leap while holding the Lightsaber!)
     * **Right Thumbstick:** Snap turn (toggle Snap / Smooth in the VR Menu)
     * **Left Menu / `Y` Button:** Open / close the World Space VR Map & Settings Menu (aim right hand + trigger to click)
     * **Right Trigger:** Fire active SWBF2 blaster / Ignite or retract Lightsaber
     * **Left Grip (near barrel):** Two-handed rifle grip stabilization
     * **Right `B` Button:** Cycle weapons (E-11, DC-15A, A280 Rebel, E-5 Droid, Pistol, Sniper, PLX-1 Rocket, **Jedi Lightsaber**)
     * **Left `X` Button:** Reload blaster / Cycle Lightsaber crystal color (Blue, Green, Purple, Red, White)
     * **Left Trigger:** Pull & throw Thermal Detonator (with blasters) — or **Force Push** shockwave (with Lightsaber, knocks back squads & reflects bolts!)
     * **Right Grip (Lightsaber):** **Lightsaber Throw & Catch** (spinning boomerang blade)
   * **Desktop Preview (no headset):**
     * `WASD` + `Left Shift` = move/sprint, hold **Right Mouse Button** = look
     * **Left Mouse Button** = fire, `1`–`5` / scroll wheel = switch blasters, `R` = reload, `G` = throw Thermal Detonator
     * `Tab` / `M` = open VR Menu, `[` / `]` = cycle maps, `Backspace` = reset to spawn

---

## Standalone Meta Quest Build (Quest 2 / 3 / 3S / Pro)

Requires Unity Hub's **Android Build Support** (SDK, NDK, OpenJDK) + **IL2CPP** module and a Quest with Developer Mode enabled over USB.

1. **Cross-compile `libSWBF2.so` (`arm64-v8a`):**
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Scripts\BuildLibsAndroid.ps1
   ```
2. **Configure & build the APK in Unity:**
   * Click **SWBF2 VR → Configure Meta Quest (Android) Build** (sets IL2CPP ARM64, Vulkan, API 29+, Single Pass Instanced OpenXR, Meta Quest Support + Touch controller profiles, and runtime shader keep-alives).
   * Click **SWBF2 VR → Build Quest APK** (outputs `Builds/Quest/BF2XR.apk`).
3. **Copy your retail SWBF2 `.lvl` files to Quest (pick either method):**
   * **Option A — Built-in Wi-Fi Uploader (no USB cable / no SideQuest):**
     Launch **BF2XR** on your Quest; it displays a local URL (e.g. `http://192.168.1.42:8080`). Open that URL in any browser on your PC (same Wi-Fi), pick your PC's `GameData\data\_lvl_pc` folder, choose **Starter Pack (8 maps)** or **Full Pack (29 maps)**, click **Upload**, and click **Launch Game on Quest**! *(You can also toggle **Wi-Fi Files** anytime from the in-VR Menu to add more maps later.)*
   * **Option B — USB ADB Script (fastest for devs):**
     ```powershell
     # Pushes APK + required core/factions/audio + 8 iconic starter maps
     powershell -ExecutionPolicy Bypass -File .\Scripts\InstallToQuest.ps1

     # Or push ALL 29 maps:
     powershell -ExecutionPolicy Bypass -File .\Scripts\InstallToQuest.ps1 -AllMaps
     ```
4. Put on your Quest and open **App Library → Unknown Sources → BF2XR**.

---

## Licensing Note

* `Native/LibSWBF2` is licensed under **GNU GPL v3**. Review GPL-3.0 obligations if you distribute compiled builds.
* Unofficial fan/research engine project — not affiliated with or endorsed by Lucasfilm Ltd. or Disney.
