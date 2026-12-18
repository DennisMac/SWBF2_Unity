using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.XR;
using SWBF2VR.Loader;
using SWBF2VR.UI;

namespace SWBF2VR.Core
{
    /// <summary>
    /// Attaches imported SWBF2 blasters to the player's right VR hand (with two-handed left-grip stabilization,
    /// diegetic ammo bar, haptic recoil, spatialized audio, weapon cycling, and left-hand physical grenades).
    /// </summary>
    public class VRBlasterSystem : MonoBehaviour
    {
        public VRPlayerRig PlayerRig;
        public VRMenuUI MenuUI;
        public BlasterBoltPool BoltPool;

        [Header("Sniper Scope Alignment (Live-Tweakable)")]
        public Vector3 SniperScopeLocalPosition = new Vector3(0f, 0.2033f, 0.0275f);
        public Vector3 SniperScopeLocalEuler = Vector3.zero;

        public string ActiveWeaponName => _activeWeapon != null ? _activeWeapon.DisplayName : "None";
        public int CurrentAmmo => _currentAmmo;
        public WeaponArsenalLoader Arsenal => _arsenal;

        public bool RefillAmmoFromDroid()
        {
            if (_activeWeapon == null || _activeWeapon.IsLightsaber) return false;
            if (_currentAmmo >= _activeWeapon.ClipSize && _reloadRemaining <= 0f) return false;
            _currentAmmo = _activeWeapon.ClipSize;
            _reloadRemaining = 0f;
            return true;
        }

        private WeaponArsenalLoader _arsenal;
        private int _weaponIndex;
        private WeaponDefinition _activeWeapon;
        private int _currentAmmo;
        private float _cooldown;
        private float _reloadRemaining;

        private GameObject _weaponMount;
        private GameObject _weaponModelGo;
        private Transform _muzzleTransform;
        private Light _muzzleLight;
        private float _muzzleLightTimer;

        // Diegetic ammo bar above blaster receiver
        private GameObject _ammoBarRoot;
        private Transform _ammoBarFill;
        private Material _ammoBarMat;

        // Hero Lightsaber instance (active when weapon.IsLightsaber is true)
        private VRLightsaber _lightsaber;
        private Transform _activeScopeTransform;

        // Input edge tracking & recoil
        private bool _prevTrigger;
        private bool _prevSwitchBtn;
        private bool _prevReloadBtn;
        private bool _prevRightGrip;
        private bool _prevLeftForceTrig;
        private float _recoilKick;

        // Left-hand physical grenade throwing
        private bool _holdingGrenade;
        private GameObject _heldGrenadeVisual;
        private readonly Vector3[] _leftHandPosHistory = new Vector3[6];
        private int _historyIdx;

        private void Start()
        {
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (MenuUI == null) MenuUI = FindFirstObjectByType<VRMenuUI>();
            if (BoltPool == null)
            {
                BoltPool = FindFirstObjectByType<BlasterBoltPool>();
                if (BoltPool == null)
                {
                    var poolGo = new GameObject("BlasterBoltPool");
                    BoltPool = poolGo.AddComponent<BlasterBoltPool>();
                }
            }

            if (_arsenal != null)
            {
                if (_weaponMount == null) BuildWeaponMount();
                return;
            }

            LocalConfig cfg = LocalConfig.Load();
            string lvlRoot = cfg.GetLvlPcRoot();
            if (LocalConfig.IsValidLvlPcDir(lvlRoot))
            {
                ReloadArsenal(lvlRoot);
            }
            else
            {
                BuildWeaponMount();
            }
        }

        public void ReloadArsenal(string lvlRoot)
        {
            if (string.IsNullOrEmpty(lvlRoot) || !System.IO.Directory.Exists(lvlRoot)) return;

            _arsenal?.Dispose();
            _arsenal = new WeaponArsenalLoader();
            _arsenal.Load(lvlRoot);
            BoltPool?.SetAudioClips(_arsenal.ExplosionSound, _arsenal.ExplosionSounds, _arsenal.LaserImpactSounds);

            if (_weaponMount == null)
            {
                BuildWeaponMount();
            }
            else if (_lightsaber != null)
            {
                Destroy(_lightsaber.gameObject);
                var saberGo = new GameObject("VR_Lightsaber");
                saberGo.transform.SetParent(_weaponMount.transform, false);
                _lightsaber = saberGo.AddComponent<VRLightsaber>();
                _lightsaber.Initialize(_arsenal, BoltPool);
            }

            if (_arsenal.Weapons.Count > 0)
            {
                EquipWeapon(0, playSound: false);
            }
        }

        public void EquipDefaultWeaponForFaction(SwbfFaction faction)
        {
            if (_arsenal == null || _arsenal.Weapons.Count == 0) return;
            string targetClass = faction switch
            {
                SwbfFaction.Republic => "rep_weap_inf_rifle",
                SwbfFaction.Rebels => "all_weap_inf_rifle",
                SwbfFaction.CIS => "cis_weap_inf_rifle",
                _ => "imp_weap_inf_rifle"
            };
            for (int i = 0; i < _arsenal.Weapons.Count; i++)
            {
                if (string.Equals(_arsenal.Weapons[i].EntityClassName, targetClass, System.StringComparison.OrdinalIgnoreCase))
                {
                    EquipWeapon(i, playSound: false);
                    return;
                }
            }
        }

        private void Update()
        {
            if (_activeWeapon == null || _weaponMount == null) return;

            // Keep hands free while inspecting characters in gallery or piloting a vehicle
            SWBF2VR.Conquest.CharacterGalleryManager gallery = FindFirstObjectByType<SWBF2VR.Conquest.CharacterGalleryManager>();
            bool hideWeapons = (gallery != null && gallery.IsGalleryActive) || (PlayerRig != null && PlayerRig.IsInVehicle);
            if (_weaponMount.activeSelf == hideWeapons)
            {
                _weaponMount.SetActive(!hideWeapons);
            }
            if (hideWeapons) return;

            float dt = Time.deltaTime;
            _cooldown = Mathf.Max(0f, _cooldown - dt);

            if (_muzzleLight != null && _muzzleLight.enabled)
            {
                _muzzleLightTimer -= dt;
                if (_muzzleLightTimer <= 0f) _muzzleLight.enabled = false;
            }

            if (_reloadRemaining > 0f)
            {
                _reloadRemaining -= dt;
                if (_reloadRemaining <= 0f)
                {
                    _currentAmmo = _activeWeapon.ClipSize;
                }
            }

            _recoilKick = Mathf.Lerp(_recoilKick, 0f, dt * 16f);

            bool xrActive = IsXrRunning();
            TrackLeftHandVelocity();
            UpdateWeaponPose(xrActive);
            UpdateDiegeticAmmoBar();

            if (_activeScopeTransform != null)
            {
                _activeScopeTransform.localPosition = SniperScopeLocalPosition;
                _activeScopeTransform.localEulerAngles = SniperScopeLocalEuler;
            }

            // Do not fire or throw grenades while clicking inside the VR menu
            if (MenuUI != null && MenuUI.IsOpen)
            {
                _prevTrigger = true;
                return;
            }

            HandleWeaponSwitchAndReload(xrActive);
            HandleFiring(xrActive);
            HandleGrenades(xrActive);
        }

        private void BuildWeaponMount()
        {
            Transform parent = PlayerRig != null && PlayerRig.RightHand != null ? PlayerRig.RightHand : transform;

            // Hide default debug cube on RightHand once weapon mount is created
            Transform debugCube = parent.Find("Visual");
            if (debugCube != null) debugCube.gameObject.SetActive(false);

            _weaponMount = new GameObject("VR_WeaponMount");
            _weaponMount.transform.SetParent(parent, false);

            var muzzleGo = new GameObject("Muzzle");
            muzzleGo.transform.SetParent(_weaponMount.transform, false);
            _muzzleTransform = muzzleGo.transform;

            _muzzleLight = muzzleGo.AddComponent<Light>();
            _muzzleLight.type = LightType.Point;
            _muzzleLight.range = 4.5f;
            _muzzleLight.intensity = 5f;
            _muzzleLight.shadows = LightShadows.None;
            _muzzleLight.enabled = false;

            // Diegetic ammo gauge mounted cleanly above the rear of the blaster
            var barBg = GameObject.CreatePrimitive(PrimitiveType.Cube);
            barBg.name = "AmmoBarBg";
            Destroy(barBg.GetComponent<Collider>());
            barBg.transform.SetParent(_weaponMount.transform, false);
            barBg.transform.localPosition = new Vector3(0f, 0.11f, 0.03f);
            barBg.transform.localScale = new Vector3(0.068f, 0.011f, 0.006f);
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            var bgMr = barBg.GetComponent<MeshRenderer>();
            bgMr.shadowCastingMode = ShadowCastingMode.Off;
            bgMr.material = new Material(unlit) { color = new Color(0.06f, 0.08f, 0.12f) };
            _ammoBarRoot = barBg;

            var barFill = GameObject.CreatePrimitive(PrimitiveType.Cube);
            barFill.name = "AmmoBarFill";
            Destroy(barFill.GetComponent<Collider>());
            barFill.transform.SetParent(barBg.transform, false);
            barFill.transform.localPosition = new Vector3(0f, 0f, -0.15f);
            barFill.transform.localScale = new Vector3(0.94f, 0.72f, 0.9f);
            var fillMr = barFill.GetComponent<MeshRenderer>();
            fillMr.shadowCastingMode = ShadowCastingMode.Off;
            _ammoBarMat = new Material(unlit) { color = Color.cyan };
            fillMr.material = _ammoBarMat;
            _ammoBarFill = barFill.transform;

            // Create Hero Lightsaber child under weapon mount
            var saberGo = new GameObject("VR_Lightsaber");
            saberGo.transform.SetParent(_weaponMount.transform, false);
            _lightsaber = saberGo.AddComponent<VRLightsaber>();
            _lightsaber.Initialize(_arsenal, BoltPool);
        }

        public void EquipWeapon(int index, bool playSound = true)
        {
            if (_arsenal == null || _arsenal.Weapons.Count == 0) return;

            _weaponIndex = ((index % _arsenal.Weapons.Count) + _arsenal.Weapons.Count) % _arsenal.Weapons.Count;
            _activeWeapon = _arsenal.Weapons[_weaponIndex];
            _currentAmmo = _activeWeapon.ClipSize;
            _reloadRemaining = 0f;
            _cooldown = 0.15f;

            if (_weaponModelGo != null) Destroy(_weaponModelGo);
            if (_activeScopeTransform != null)
            {
                Destroy(_activeScopeTransform.gameObject);
                _activeScopeTransform = null;
            }

            bool isSaber = _activeWeapon.IsLightsaber;
            if (_ammoBarRoot != null) _ammoBarRoot.SetActive(!isSaber);
            if (_lightsaber != null) _lightsaber.SetEquipped(isSaber);

            if (!isSaber)
            {
                _weaponModelGo = new GameObject($"Weapon_{_activeWeapon.DisplayName}");
                _weaponModelGo.transform.SetParent(_weaponMount.transform, false);

                if (_activeWeapon.Model != null && _activeWeapon.Model.RenderMesh != null)
                {
                    _weaponModelGo.transform.localPosition = _activeWeapon.ModelPositionOffset;
                    _weaponModelGo.transform.localEulerAngles = _activeWeapon.ModelRotationOffsetEuler;
                    var mf = _weaponModelGo.AddComponent<MeshFilter>();
                    mf.sharedMesh = _activeWeapon.Model.RenderMesh;
                    var mr = _weaponModelGo.AddComponent<MeshRenderer>();
                    mr.sharedMaterials = _activeWeapon.Model.Materials;
                }
                else
                {
                    var fallback = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    Destroy(fallback.GetComponent<Collider>());
                    fallback.transform.SetParent(_weaponModelGo.transform, false);
                    fallback.transform.localPosition = new Vector3(0f, 0.02f, 0.18f);
                    fallback.transform.localScale = new Vector3(0.045f, 0.075f, 0.44f);
                }

                _muzzleTransform.localPosition = _activeWeapon.MuzzleLocalPosition;

                if (_activeWeapon.HasOpticalScope)
                {
                    var scopeGo = new GameObject("VR_SniperScope");
                    scopeGo.transform.SetParent(_weaponMount.transform, false);
                    scopeGo.transform.localPosition = SniperScopeLocalPosition;
                    scopeGo.transform.localEulerAngles = SniperScopeLocalEuler;
                    var scope = scopeGo.AddComponent<VRSniperScope>();
                    scope.ZoomInSound = _arsenal.ScopeZoomInSound;
                    scope.ZoomOutSound = _arsenal.ScopeZoomOutSound;
                    _activeScopeTransform = scopeGo.transform;
                }

                if (playSound && _arsenal.SwitchSound != null)
                {
                    BlasterBoltPool.PlayOneShot3D(_weaponMount.transform.position, _arsenal.SwitchSound, 0.5f);
                }
            }

            Debug.Log($"[SWBF2VR] Equipped: {_activeWeapon.DisplayName}");
        }

        private void UpdateWeaponPose(bool xrActive)
        {
            if (xrActive && PlayerRig != null && PlayerRig.RightHand != null)
            {
                // Re-attach to RightHand if previously detached for desktop preview
                if (_weaponMount.transform.parent != PlayerRig.RightHand)
                {
                    _weaponMount.transform.SetParent(PlayerRig.RightHand, false);
                }

                bool twoHanded = IsTwoHandedGripping();
                if (twoHanded && PlayerRig.LeftHand != null)
                {
                    Vector3 aimDir = (PlayerRig.LeftHand.position - PlayerRig.RightHand.position).normalized;
                    if (aimDir.sqrMagnitude > 0.001f)
                    {
                        _weaponMount.transform.rotation = Quaternion.LookRotation(aimDir, PlayerRig.RightHand.up);
                    }
                }
                else
                {
                    _weaponMount.transform.localRotation = Quaternion.Euler(-_recoilKick * 8f, 0f, 0f);
                }
                _weaponMount.transform.localPosition = new Vector3(0f, 0f, -_recoilKick * 0.035f);
            }
            else if (PlayerRig != null && PlayerRig.PlayerCamera != null)
            {
                // Desktop preview: mount neatly in lower-right viewmodel space attached to camera
                if (_weaponMount.transform.parent != PlayerRig.PlayerCamera.transform)
                {
                    _weaponMount.transform.SetParent(PlayerRig.PlayerCamera.transform, false);
                }
                _weaponMount.transform.localPosition = new Vector3(0.24f, -0.22f, 0.42f - _recoilKick * 0.04f);
                _weaponMount.transform.localRotation = Quaternion.Euler(-_recoilKick * 6f, 0f, 0f);
            }
        }

        private bool IsTwoHandedGripping()
        {
            if (!_activeWeapon.SupportsTwoHandGrip || PlayerRig == null || PlayerRig.LeftHand == null || PlayerRig.RightHand == null)
                return false;

            var left = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
            if (!left.isValid || !left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.grip, out float grip) || grip < 0.65f)
                return false;

            float handDist = Vector3.Distance(PlayerRig.LeftHand.position, PlayerRig.RightHand.position);
            return handDist > 0.14f && handDist < 0.72f;
        }

        private void HandleWeaponSwitchAndReload(bool xrActive)
        {
            bool switchNow = false;
            bool reloadNow = false;

            if (xrActive)
            {
                var right = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.RightHand);
                if (right.isValid)
                {
                    right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.secondaryButton, out switchNow); // Right B
                }
                var left = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
                if (left.isValid)
                {
                    left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primaryButton, out reloadNow); // Left X
                }
            }
            else if (Keyboard.current != null)
            {
                Keyboard kb = Keyboard.current;
                if (kb.digit1Key.wasPressedThisFrame) EquipWeapon(0);
                else if (kb.digit2Key.wasPressedThisFrame) EquipWeapon(1);
                else if (kb.digit3Key.wasPressedThisFrame) EquipWeapon(2);
                else if (kb.digit4Key.wasPressedThisFrame) EquipWeapon(3);
                else if (kb.digit5Key.wasPressedThisFrame) EquipWeapon(4);
                else if (kb.digit6Key.wasPressedThisFrame) EquipWeapon(5);
                else if (kb.digit7Key.wasPressedThisFrame) EquipWeapon(6);
                else if (kb.digit8Key.wasPressedThisFrame) EquipWeapon(7);
                if (kb.rKey.wasPressedThisFrame)
                {
                    if (_activeWeapon.IsLightsaber) _lightsaber?.CycleCrystalColor();
                    else StartReload();
                }

                if (Mouse.current != null)
                {
                    float scroll = Mouse.current.scroll.ReadValue().y;
                    if (scroll > 0.5f) EquipWeapon(_weaponIndex + 1);
                    else if (scroll < -0.5f) EquipWeapon(_weaponIndex - 1);
                }
            }

            if (switchNow && !_prevSwitchBtn)
            {
                EquipWeapon(_weaponIndex + 1);
            }
            if (reloadNow && !_prevReloadBtn)
            {
                if (_activeWeapon.IsLightsaber) _lightsaber?.CycleCrystalColor();
                else StartReload();
            }
            _prevSwitchBtn = switchNow;
            _prevReloadBtn = reloadNow;
        }

        private void HandleFiring(bool xrActive)
        {
            bool triggerNow = false;
            if (xrActive)
            {
                var right = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.RightHand);
                if (right.isValid && right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float trig))
                {
                    triggerNow = trig > 0.55f;
                }
            }
            else if (Mouse.current != null)
            {
                triggerNow = Mouse.current.leftButton.isPressed;
            }

            if (_activeWeapon.IsLightsaber)
            {
                bool pressedEdge = triggerNow && !_prevTrigger;
                _prevTrigger = triggerNow;
                if (pressedEdge && _lightsaber != null)
                {
                    if (xrActive) _lightsaber.ToggleIgnition();
                    else _lightsaber.TriggerDesktopSlash();
                }
                return;
            }

            bool wantsFire = _activeWeapon.IsAutomatic ? triggerNow : (triggerNow && !_prevTrigger);
            _prevTrigger = triggerNow;

            if (!wantsFire || _cooldown > 0f || _reloadRemaining > 0f) return;

            if (_currentAmmo <= 0)
            {
                StartReload();
                return;
            }

            FireCurrentWeapon(xrActive);
        }

        private void FireCurrentWeapon(bool xrActive)
        {
            _currentAmmo--;
            _cooldown = _activeWeapon.ShotDelay;

            bool twoHanded = xrActive && IsTwoHandedGripping();
            float spread = _activeWeapon.SpreadDegrees * (twoHanded ? 0.45f : 1.0f);

            Vector3 muzzlePos = _muzzleTransform.position;
            Vector3 aimDir = _muzzleTransform.forward;

            // On desktop preview, aim straight toward camera center for crisp testing
            if (!xrActive && PlayerRig != null && PlayerRig.PlayerCamera != null)
            {
                Ray camRay = new Ray(PlayerRig.PlayerCamera.transform.position, PlayerRig.PlayerCamera.transform.forward);
                Vector3 targetPt = Physics.Raycast(camRay, out RaycastHit hit, 250f, ~0, QueryTriggerInteraction.Ignore)
                    ? hit.point
                    : camRay.GetPoint(120f);
                aimDir = (targetPt - muzzlePos).normalized;
            }

            if (spread > 0.01f)
            {
                Quaternion jitter = Quaternion.Euler(
                    Random.Range(-spread, spread),
                    Random.Range(-spread, spread),
                    0f);
                aimDir = (jitter * aimDir).normalized;
            }

            float weaponDamage = _activeWeapon.IsExplosive ? 160f : (_activeWeapon.BoltSpeed > 180f ? 100f : 36f);
            BoltPool.FireBolt(muzzlePos, aimDir, _activeWeapon, ownerTeam: 1, damage: weaponDamage, fromPlayer: true);

            // Muzzle flash light & kick
            if (_muzzleLight != null)
            {
                _muzzleLight.color = _activeWeapon.BoltColor;
                _muzzleLight.enabled = true;
                _muzzleLightTimer = 0.045f;
            }
            _recoilKick = Mathf.Clamp(_recoilKick + (twoHanded ? 0.45f : 1.0f), 0f, 1.5f);

            // Spatialized blaster sound
            if (_activeWeapon.FireSound != null)
            {
                BlasterBoltPool.PlayOneShot3D(muzzlePos, _activeWeapon.FireSound, 0.72f, 1.5f, 65f, Random.Range(0.95f, 1.06f));
            }

            // VR Controller haptic impulse
            if (xrActive)
            {
                SendHaptic(UnityEngine.XR.XRNode.RightHand, _activeWeapon.IsExplosive ? 0.85f : 0.35f, 0.06f);
                if (twoHanded)
                {
                    SendHaptic(UnityEngine.XR.XRNode.LeftHand, 0.25f, 0.05f);
                }
            }

            if (_currentAmmo <= 0)
            {
                StartReload();
            }
        }

        private void StartReload()
        {
            if (_activeWeapon == null || _reloadRemaining > 0f || _currentAmmo == _activeWeapon.ClipSize) return;
            _reloadRemaining = _activeWeapon.ReloadTime;
            if (_arsenal != null && _arsenal.ReloadSound != null)
            {
                BlasterBoltPool.PlayOneShot3D(_weaponMount.transform.position, _arsenal.ReloadSound, 0.55f);
            }
        }

        private void HandleGrenades(bool xrActive)
        {
            // When wielding the Jedi Lightsaber: Left Trigger = Force Push, Right Grip = Lightsaber Throw & Catch
            if (_activeWeapon != null && _activeWeapon.IsLightsaber && _lightsaber != null)
            {
                if (_holdingGrenade)
                {
                    _holdingGrenade = false;
                    ShowHeldGrenade(false);
                }

                if (xrActive)
                {
                    var left = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
                    bool leftTrig = left.isValid && left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float lt) && lt > 0.6f;
                    if (leftTrig && !_prevLeftForceTrig && PlayerRig != null)
                    {
                        Transform originTf = PlayerRig.LeftHand != null ? PlayerRig.LeftHand : PlayerRig.PlayerCamera.transform;
                        _lightsaber.TryForcePush(originTf.position, originTf.forward, xrActive: true);
                    }
                    _prevLeftForceTrig = leftTrig;

                    var right = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.RightHand);
                    bool rightGrip = right.isValid && right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.grip, out float rg) && rg > 0.65f;
                    if (rightGrip && !_prevRightGrip && PlayerRig != null && PlayerRig.RightHand != null)
                    {
                        _lightsaber.TryStartSaberThrow(PlayerRig.RightHand.position, PlayerRig.RightHand.forward, xrActive: true);
                    }
                    _prevRightGrip = rightGrip;
                }
                else if (Keyboard.current != null && PlayerRig != null && PlayerRig.PlayerCamera != null)
                {
                    Transform cam = PlayerRig.PlayerCamera.transform;
                    if (Keyboard.current.qKey.wasPressedThisFrame)
                    {
                        _lightsaber.TryForcePush(cam.position, cam.forward, xrActive: false);
                    }
                    if (Keyboard.current.eKey.wasPressedThisFrame)
                    {
                        _lightsaber.TryStartSaberThrow(cam.position + cam.right * 0.25f, cam.forward, xrActive: false);
                    }
                }
                return;
            }

            if (xrActive && PlayerRig != null && PlayerRig.LeftHand != null)
            {
                var left = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
                bool leftTrig = left.isValid && left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float t) && t > 0.6f;

                if (leftTrig && !_holdingGrenade)
                {
                    _holdingGrenade = true;
                    ShowHeldGrenade(true);
                    SendHaptic(UnityEngine.XR.XRNode.LeftHand, 0.2f, 0.04f);
                }
                else if (!leftTrig && _holdingGrenade)
                {
                    _holdingGrenade = false;
                    ShowHeldGrenade(false);

                    Vector3 throwVel = ComputeLeftHandVelocity() * 1.35f;
                    if (throwVel.magnitude < 2.5f)
                    {
                        throwVel = PlayerRig.LeftHand.forward * 10f + Vector3.up * 2.5f;
                    }
                    BoltPool.SpawnThrownGrenade(PlayerRig.LeftHand.position, throwVel, _arsenal?.GrenadeModel);
                    AudioClip throwClip = WeaponArsenalLoader.PickRandom(_arsenal?.ThrowSounds);
                    if (throwClip != null) BlasterBoltPool.PlayOneShot3D(PlayerRig.LeftHand.position, throwClip, 0.7f, 1.5f, 25f);
                    SendHaptic(UnityEngine.XR.XRNode.LeftHand, 0.45f, 0.06f);
                }
            }
            else if (Keyboard.current != null && Keyboard.current.gKey.wasPressedThisFrame && PlayerRig != null && PlayerRig.PlayerCamera != null)
            {
                Transform cam = PlayerRig.PlayerCamera.transform;
                Vector3 spawnPos = cam.position + cam.forward * 0.65f + Vector3.down * 0.1f;
                Vector3 vel = cam.forward * 15f + Vector3.up * 3.5f;
                BoltPool.SpawnThrownGrenade(spawnPos, vel, _arsenal?.GrenadeModel);
                AudioClip throwClip = WeaponArsenalLoader.PickRandom(_arsenal?.ThrowSounds);
                if (throwClip != null) BlasterBoltPool.PlayOneShot3D(spawnPos, throwClip, 0.7f, 1.5f, 25f);
            }
        }

        private void ShowHeldGrenade(bool visible)
        {
            if (PlayerRig == null || PlayerRig.LeftHand == null) return;
            if (visible && _heldGrenadeVisual == null)
            {
                _heldGrenadeVisual = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                _heldGrenadeVisual.name = "HeldThermalDetonator";
                Destroy(_heldGrenadeVisual.GetComponent<Collider>());
                _heldGrenadeVisual.transform.SetParent(PlayerRig.LeftHand, false);
                _heldGrenadeVisual.transform.localScale = Vector3.one * 0.095f;
                Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
                _heldGrenadeVisual.GetComponent<MeshRenderer>().material = new Material(unlit) { color = new Color(1f, 0.25f, 0.1f) };
            }
            if (_heldGrenadeVisual != null)
            {
                _heldGrenadeVisual.SetActive(visible);
            }
        }

        private void TrackLeftHandVelocity()
        {
            if (PlayerRig == null || PlayerRig.LeftHand == null) return;
            _leftHandPosHistory[_historyIdx] = PlayerRig.LeftHand.position;
            _historyIdx = (_historyIdx + 1) % _leftHandPosHistory.Length;
        }

        private Vector3 ComputeLeftHandVelocity()
        {
            int newest = (_historyIdx - 1 + _leftHandPosHistory.Length) % _leftHandPosHistory.Length;
            int oldest = _historyIdx;
            float span = Mathf.Max(0.01f, (_leftHandPosHistory.Length - 1) * Time.deltaTime);
            return (_leftHandPosHistory[newest] - _leftHandPosHistory[oldest]) / span;
        }

        private void UpdateDiegeticAmmoBar()
        {
            if (_ammoBarFill == null || _ammoBarMat == null || _activeWeapon == null) return;

            if (_reloadRemaining > 0f)
            {
                float progress = 1f - (_reloadRemaining / Mathf.Max(0.1f, _activeWeapon.ReloadTime));
                _ammoBarFill.localScale = new Vector3(Mathf.Lerp(0.05f, 0.94f, progress), 0.72f, 0.9f);
                _ammoBarMat.color = Color.yellow;
            }
            else
            {
                float frac = Mathf.Clamp01((float)_currentAmmo / Mathf.Max(1, _activeWeapon.ClipSize));
                _ammoBarFill.localScale = new Vector3(Mathf.Max(0.02f, 0.94f * frac), 0.72f, 0.9f);
                _ammoBarMat.color = frac > 0.35f ? _activeWeapon.BoltColor : Color.red;
            }
        }

        private static void SendHaptic(UnityEngine.XR.XRNode node, float amplitude, float duration)
        {
            var dev = InputDevices.GetDeviceAtXRNode(node);
            if (dev.isValid && dev.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
            {
                dev.SendHapticImpulse(0u, amplitude, duration);
            }
        }

        private static bool IsXrRunning()
        {
            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            for (int i = 0; i < displays.Count; i++)
            {
                if (displays[i].running) return true;
            }
            return false;
        }

        private void OnDestroy()
        {
            _arsenal?.Dispose();
            _arsenal = null;
        }
    }
}
