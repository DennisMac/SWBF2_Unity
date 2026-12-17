using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.XR;
using SWBF2VR.Core;
using SWBF2VR.Loader;
using SWBF2VR.UI;

namespace SWBF2VR.Conquest
{
    /// <summary>
    /// Flat studio inspection gallery displaying every loaded SWBF2 faction character
    /// (Republic, CIS, Rebels, Empire — Assault, Sniper, Heavy) with full textures, weapons,
    /// and live ZAABIN animations so you can walk around and inspect them closely in VR or Desktop.
    /// Can run standalone in Assets/Scenes/CharacterGallery.unity OR on-demand from the VR Menu.
    /// </summary>
    public sealed class CharacterGalleryManager : MonoBehaviour
    {
        public VRPlayerRig PlayerRig;
        public bool AutoBuildOnStart = false;

        public bool IsGalleryActive => _galleryRoot != null;
        public GalleryAnimMode CurrentAnimMode { get; private set; } = GalleryAnimMode.RunForward;
        public float PlaybackSpeed { get; private set; } = 1.0f;
        public bool ShowWeapons { get; private set; } = true;

        private sealed class ShowcaseEntry
        {
            public string FactionLabel;
            public string RoleLabel;
            public string ModelName;
            public GameObject Root;
            public SwbfHumanAnimator Animator;
            public GameObject WeaponGo;
            public TextMesh InfoText;
        }

        private GameObject _galleryRoot;
        private TextMesh _bannerText;
        private readonly List<ShowcaseEntry> _entries = new List<ShowcaseEntry>();
        private WeaponArsenalLoader _ownedArsenal;

        private bool _prevNextAnimBtn;
        private bool _prevSpeedBtn;
        private bool _prevWeaponBtn;

        private void Start()
        {
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (AutoBuildOnStart)
            {
                OpenStandaloneGallery();
            }
        }

        /// <summary>
        /// Standalone entry point used by Assets/Scenes/CharacterGallery.unity.
        /// </summary>
        public void OpenStandaloneGallery()
        {
            LocalConfig cfg = LocalConfig.Load();
            string lvlRoot = cfg.GetLvlPcRoot();
            if (string.IsNullOrEmpty(lvlRoot))
            {
                Debug.LogError("[SWBF2VR] CharacterGallery: SWBF2 _lvl_pc path not found.");
                return;
            }

            _ownedArsenal?.Dispose();
            _ownedArsenal = new WeaponArsenalLoader();
            _ownedArsenal.Load(lvlRoot);
            BuildGallery(_ownedArsenal);
        }

        /// <summary>
        /// Builds the flat inspection stage using an already-loaded WeaponArsenalLoader.
        /// </summary>
        public void BuildGallery(WeaponArsenalLoader arsenal)
        {
            CloseGallery();
            if (arsenal == null) return;
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();

            _galleryRoot = new GameObject("SWBF2_CharacterGalleryRoot");
            BuildStudioFloorAndLighting(_galleryRoot.transform);

            SwbfFaction[] factions =
            {
                SwbfFaction.Republic,
                SwbfFaction.CIS,
                SwbfFaction.Rebels,
                SwbfFaction.Empire
            };

            // Arrange 4 faction rows (2.6m apart in Z) x 3 classes (Assault, Sniper, Heavy, 2.3m apart in X)
            for (int f = 0; f < factions.Length; f++)
            {
                FactionLoadout loadout = arsenal.GetFactionLoadout(factions[f]);
                if (loadout == null) continue;

                float rowZ = 3.2f + f * 3.0f;
                SpawnCharacter(loadout, "Assault", false, loadout.AssaultModel, loadout.AssaultWeapon, arsenal.HumanAnimations, new Vector3(-2.6f, 0f, rowZ));
                SpawnCharacter(loadout, "Sniper", false, loadout.SniperModel, loadout.SniperWeapon, arsenal.HumanAnimations, new Vector3(0.0f, 0f, rowZ));
                SpawnCharacter(loadout, "Heavy", true, loadout.HeavyModel, loadout.HeavyWeapon, arsenal.HumanAnimations, new Vector3(2.6f, 0f, rowZ));
            }

            BuildControlSign(_galleryRoot.transform);
            RefreshBannerText();

            if (PlayerRig != null)
            {
                PlayerRig.TeleportTo(new Vector3(0f, 0.05f, -1.2f), Quaternion.identity);
            }

            Debug.Log($"[SWBF2VR] Character Gallery opened with {_entries.Count} faction models.");
        }

        public void CloseGallery()
        {
            _entries.Clear();
            _bannerText = null;
            if (_galleryRoot != null)
            {
                Destroy(_galleryRoot);
                _galleryRoot = null;
            }
        }

        public void CycleAnimMode()
        {
            int count = Enum.GetValues(typeof(GalleryAnimMode)).Length;
            CurrentAnimMode = (GalleryAnimMode)(((int)CurrentAnimMode + 1) % count);
            RefreshBannerText();
        }

        public void CyclePlaybackSpeed()
        {
            if (PlaybackSpeed > 0.8f) PlaybackSpeed = 0.25f;
            else if (PlaybackSpeed > 0.05f) PlaybackSpeed = 0f;
            else PlaybackSpeed = 1.0f;
            RefreshBannerText();
        }

        public void ToggleWeapons()
        {
            ShowWeapons = !ShowWeapons;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].WeaponGo != null) _entries[i].WeaponGo.SetActive(ShowWeapons);
            }
            RefreshBannerText();
        }

        private void Update()
        {
            if (_galleryRoot == null) return;

            HandleGalleryInput();

            float dt = Time.deltaTime * PlaybackSpeed;
            for (int i = 0; i < _entries.Count; i++)
            {
                ShowcaseEntry entry = _entries[i];
                if (entry.Animator != null)
                {
                    entry.Animator.TickGalleryPreview(dt, CurrentAnimMode);
                }
            }
        }

        private void HandleGalleryInput()
        {
            // Ignore gallery shortcuts while VR Menu is open
            VRMenuUI menu = FindFirstObjectByType<VRMenuUI>();
            if (menu != null && menu.IsOpen) return;

            bool nextAnim = false;
            bool cycleSpeed = false;
            bool toggleWeap = false;

            var right = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.RightHand);
            if (right.isValid)
            {
                right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.secondaryButton, out cycleSpeed); // Right B
            }
            var left = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
            if (left.isValid)
            {
                left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primaryButton, out nextAnim); // Left X
                if (left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float lt))
                {
                    toggleWeap = lt > 0.65f; // Left Trigger
                }
            }

            if (Keyboard.current != null)
            {
                if (Keyboard.current.rightArrowKey.wasPressedThisFrame || Keyboard.current.nKey.wasPressedThisFrame)
                    CycleAnimMode();
                if (Keyboard.current.pKey.wasPressedThisFrame)
                    CyclePlaybackSpeed();
                if (Keyboard.current.tKey.wasPressedThisFrame)
                    ToggleWeapons();
            }

            if (nextAnim && !_prevNextAnimBtn) CycleAnimMode();
            if (cycleSpeed && !_prevSpeedBtn) CyclePlaybackSpeed();
            if (toggleWeap && !_prevWeaponBtn) ToggleWeapons();

            _prevNextAnimBtn = nextAnim;
            _prevSpeedBtn = cycleSpeed;
            _prevWeaponBtn = toggleWeap;
        }

        private void SpawnCharacter(
            FactionLoadout loadout,
            string roleLabel,
            bool isHeavy,
            ImportedModel model,
            WeaponDefinition weapon,
            SwbfHumanAnimLibrary animLib,
            Vector3 position)
        {
            var go = new GameObject($"Gallery_{loadout.ShortName}_{roleLabel}");
            go.transform.SetParent(_galleryRoot.transform, false);
            go.transform.position = position;
            // Face the player standing at Z = -1.2
            go.transform.rotation = Quaternion.Euler(0f, 180f, 0f);

            // Clean circular pedestal marker on the floor
            var pad = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pad.name = "Pedestal";
            Destroy(pad.GetComponent<Collider>());
            pad.transform.SetParent(go.transform, false);
            pad.transform.localPosition = new Vector3(0f, 0.01f, 0f);
            pad.transform.localScale = new Vector3(1.1f, 0.01f, 1.1f);
            Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var padMat = new Material(lit)
            {
                color = Color.Lerp(loadout.BoltColor, new Color(0.28f, 0.30f, 0.34f), 0.65f)
            };
            pad.GetComponent<MeshRenderer>().material = padMat;

            var visRoot = new GameObject("VisualRoot");
            visRoot.transform.SetParent(go.transform, false);

            SwbfHumanAnimator animator = null;
            GameObject weaponGo = null;
            int boneCount = 0;

            if (model != null && model.RenderMesh != null)
            {
                Dictionary<string, Transform> bones = MeshImporter.InstantiateSkinned(model, visRoot.transform, out _);
                boneCount = bones != null ? bones.Count : 0;

                if (animLib != null && animLib.IsValid && bones != null && bones.Count > 0)
                {
                    animator = go.AddComponent<SwbfHumanAnimator>();
                    animator.Initialize(bones, animLib, isHeavy);
                }

                // Attach faction weapon onto right hand bone (matching SoldierBot)
                if (weapon != null && weapon.Model != null && weapon.Model.RenderMesh != null && bones != null)
                {
                    Transform handBone = FindBone(bones, "hp_weapons", "bone_r_hand", "bone_r_forearm", "bone_r_upperarm");
                    weaponGo = new GameObject($"Weapon_{weapon.DisplayName}");
                    if (handBone != null)
                    {
                        weaponGo.transform.SetParent(handBone, false);
                        weaponGo.transform.localPosition = new Vector3(0f, 0f, 0.04f);
                        weaponGo.transform.localRotation = Quaternion.Euler(weapon.ModelRotationOffsetEuler);
                    }
                    else
                    {
                        weaponGo.transform.SetParent(visRoot.transform, false);
                        weaponGo.transform.localPosition = new Vector3(0.22f, 1.15f, 0.25f);
                        weaponGo.transform.localRotation = Quaternion.Euler(weapon.ModelRotationOffsetEuler);
                    }

                    var mf = weaponGo.AddComponent<MeshFilter>();
                    mf.sharedMesh = weapon.Model.RenderMesh;
                    var mr = weaponGo.AddComponent<MeshRenderer>();
                    mr.sharedMaterials = weapon.Model.Materials;
                    weaponGo.SetActive(ShowWeapons);
                }
            }

            // Floating crisp 3D label above head facing the player
            var labelGo = new GameObject("Label");
            labelGo.transform.SetParent(go.transform, false);
            labelGo.transform.localPosition = new Vector3(0f, 2.22f, 0f);
            labelGo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f); // faces -Z toward player
            labelGo.transform.localScale = Vector3.one * 0.014f;
            var tm = labelGo.AddComponent<TextMesh>();
            tm.anchor = TextAnchor.LowerCenter;
            tm.alignment = TextAlignment.Center;
            tm.fontSize = 48;
            tm.color = Color.white;
            string modelName = model != null ? model.Name : "MISSING";
            tm.text = $"{loadout.DisplayName} {roleLabel}\n{modelName}\n({boneCount} bones)";

            _entries.Add(new ShowcaseEntry
            {
                FactionLabel = loadout.DisplayName,
                RoleLabel = roleLabel,
                ModelName = modelName,
                Root = go,
                Animator = animator,
                WeaponGo = weaponGo,
                InfoText = tm
            });
        }

        private void BuildStudioFloorAndLighting(Transform parent)
        {
            Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");

            // Large flat walkable studio floor with procedural checker grid texture
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "GalleryFloor";
            floor.transform.SetParent(parent, false);
            floor.transform.position = new Vector3(0f, -0.5f, 6.5f);
            floor.transform.localScale = new Vector3(36f, 1f, 36f);

            var floorTex = CreateGridTexture(256, 32);
            var floorMat = new Material(lit);
            floorMat.SetTexture("_BaseMap", floorTex);
            floorMat.mainTexture = floorTex;
            floorMat.mainTextureScale = new Vector2(18f, 18f);
            floorMat.SetFloat("_Smoothness", 0.25f);
            floor.GetComponent<MeshRenderer>().material = floorMat;

            // Bright neutral studio lighting so textures & joints are super easy to inspect from every angle
            RenderSettings.fog = false;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.62f, 0.65f, 0.70f);
            Camera mainCam = PlayerRig != null && PlayerRig.PlayerCamera != null ? PlayerRig.PlayerCamera : Camera.main;
            if (mainCam != null)
            {
                mainCam.backgroundColor = new Color(0.24f, 0.28f, 0.34f);
            }

            // Fill light from front so character faces & armor details are clearly lit
            var fillGo = new GameObject("StudioFillLight");
            fillGo.transform.SetParent(parent, false);
            fillGo.transform.rotation = Quaternion.Euler(32f, 15f, 0f);
            var fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.intensity = 1.0f;
            fill.color = new Color(0.95f, 0.97f, 1.0f);
            fill.shadows = LightShadows.None;
        }

        private void BuildControlSign(Transform parent)
        {
            var sign = new GameObject("GalleryControlSign");
            sign.transform.SetParent(parent, false);
            sign.transform.position = new Vector3(0f, 3.4f, 1.8f);
            sign.transform.localScale = Vector3.one * 0.018f;

            _bannerText = sign.AddComponent<TextMesh>();
            _bannerText.anchor = TextAnchor.MiddleCenter;
            _bannerText.alignment = TextAlignment.Center;
            _bannerText.fontSize = 52;
            _bannerText.color = new Color(0.45f, 0.90f, 1.0f);
        }

        private void RefreshBannerText()
        {
            if (_bannerText == null) return;
            string speedStr = PlaybackSpeed < 0.05f ? "PAUSED" : (PlaybackSpeed < 0.5f ? "0.25x SLOW" : "1.0x");
            string weapStr = ShowWeapons ? "ON" : "OFF";
            _bannerText.text =
                $"CHARACTER & ANIMATION GALLERY  |  Anim: {CurrentAnimMode}  |  Speed: {speedStr}  |  Weapons: {weapStr}\n" +
                "VR: Left X = Next Anim  |  Right B = Slow/Pause  |  Left Trigger = Weapons  |  Right A = Jump  |  Left Y = Map Menu\n" +
                "Desktop: N / RightArrow = Next Anim  |  P = Slow/Pause  |  T = Weapons  |  Tab = Map Menu";

            // Update per-character bone match stats after 1 frame / immediately
            for (int i = 0; i < _entries.Count; i++)
            {
                ShowcaseEntry e = _entries[i];
                if (e.InfoText != null && e.Animator != null)
                {
                    e.Animator.TickGalleryPreview(0f, CurrentAnimMode);
                    int matched = e.Animator.GetMatchedTrackCount();
                    int total = e.Animator.BoundBoneCount;
                    e.InfoText.text = $"{e.FactionLabel} {e.RoleLabel}\n{e.ModelName}\n({total} bones | {matched} anim)";
                }
            }
        }

        private static Transform FindBone(Dictionary<string, Transform> map, params string[] names)
        {
            foreach (string n in names)
            {
                if (map.TryGetValue(n, out Transform tf)) return tf;
            }
            foreach (var kv in map)
            {
                string low = kv.Key.ToLowerInvariant();
                if (low.Contains("r_hand") || low.Contains("hp_weapon")) return kv.Value;
            }
            return null;
        }

        private static Texture2D CreateGridTexture(int size, int cell)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear
            };
            Color32 cA = new Color32(118, 124, 134, 255);
            Color32 cB = new Color32(100, 106, 116, 255);
            Color32 line = new Color32(82, 88, 98, 255);
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool border = (x % cell == 0) || (y % cell == 0);
                    bool even = (((x / cell) + (y / cell)) & 1) == 0;
                    pixels[y * size + x] = border ? line : (even ? cA : cB);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(true, false);
            return tex;
        }

        private void OnDestroy()
        {
            CloseGallery();
            _ownedArsenal?.Dispose();
            _ownedArsenal = null;
        }
    }
}
