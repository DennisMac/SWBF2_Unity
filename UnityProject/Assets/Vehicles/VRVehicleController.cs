using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.XR;
using SWBF2VR.Conquest;
using SWBF2VR.Core;
using SWBF2VR.Loader;
using SWBF2VR.UI;

namespace SWBF2VR.Vehicles
{
    /// <summary>
    /// Playable VR vehicle controller supporting 4 authentic SWBF2 archetypes:
    /// SpeederBike (74-Z, STAP), HoverTank (TX-130, AAT, AAC-1), Walker (AT-ST, AT-RT),
    /// and Starfighter (T-47 Snowspeeder, TIE Interceptor).
    /// </summary>
    public class VRVehicleController : MonoBehaviour
    {
        public VehicleDefinition Definition { get; private set; }
        public bool IsOccupied => _pilot != null;
        public bool IsAlive => !_isDestroyed;
        public float CurrentHealth { get; private set; }
        public float MaxHealth => Definition != null ? Definition.MaxHealth : 500f;
        public int OwnerTeam => IsOccupied ? 1 : 0;
        public Transform SeatAnchor => _seatAnchor;
        public float CurrentSpeed { get; private set; }

        /// <summary>
        /// When true, stick or mouse up dives and down climbs. Off by default, so stick up still climbs.
        /// Shared by every starfighter, including ones spawned after the toggle.
        /// </summary>
        public static bool InvertFlightPitch;

        private VehicleManager _manager;
        private BlasterBoltPool _boltPool;
        private ConquestManager _conquest;
        private VRMenuUI _menuUI;
        private VRPlayerRig _pilot;

        private Vector3 _homePosition;
        private Quaternion _homeRotation;
        private bool _isSpaceMap;

        private GameObject _visualRoot;
        private BoxCollider _hullCollider;
        private Transform _seatAnchor;
        private Transform _chaseAnchor;
        private Transform _activeCamAnchor;
        private Transform[] _muzzles;
        private AudioSource _engineAudio;

        // Per-vehicle 1P Cockpit & 3P Chase camera offsets (persisted via PlayerPrefs)
        private const int BakedCameraVersion = 2;
        private static bool _cameraVersionChecked;
        private static bool _preferredThirdPerson;
        private bool _isThirdPerson;
        private Vector3 _defaultChaseLocalOffset;
        private Vector3 _cockpitUserDelta;
        private Vector3 _chaseUserDelta;
        private bool _prevCamToggleBtn;
        private bool _wasAdjustingCam;
        private bool _camDirty;

        // Diegetic boarding prompt (when on foot nearby)
        private GameObject _promptRoot;
        private TextMesh _promptText;

        // Diegetic cockpit HUD & targeting reticle (when piloted)
        private GameObject _cockpitHudRoot;
        private TextMesh _cockpitHudText;
        private Transform _hpBarFill;
        private Material _hpBarMat;
        private GameObject _reticleGo;
        private GameObject _lockBracketGo;
        private GameObject _leadPipGo;
        private SpaceBattleManager _spaceBattle;
        private SpaceLockInfo _activeSpaceLock;

        // Runtime physics & combat state
        private Vector3 _velocity;
        private float _yaw;
        private float _pitch;
        private float _visualBank;
        private float _visualPitch;
        private float _walkerStridePhase;
        private int _lastStrideHalf;
        private float _primaryCooldown;
        private float _secondaryCooldown;
        private int _muzzleIdx;
        private float _boardDebounce;
        private bool _prevLeftGrip;
        private bool _isDestroyed;
        private float _respawnTimer;

        // Reusable weapon descriptors for BlasterBoltPool
        private WeaponDefinition _primaryBoltSpec;
        private WeaponDefinition _secondaryRocketSpec;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        public void Initialize(
            VehicleDefinition def,
            Vector3 homePosition,
            Quaternion homeRotation,
            VehicleManager manager,
            BlasterBoltPool boltPool,
            ConquestManager conquest,
            VRMenuUI menuUI,
            bool isSpaceMap = false)
        {
            Definition = def;
            _homePosition = homePosition;
            _homeRotation = homeRotation;
            _isSpaceMap = isSpaceMap;
            _manager = manager;
            _boltPool = boltPool;
            _conquest = conquest;
            _menuUI = menuUI;

            CurrentHealth = def.MaxHealth;
            _yaw = homeRotation.eulerAngles.y;
            _pitch = 0f;

            _primaryBoltSpec = new WeaponDefinition
            {
                DisplayName = def.DisplayName + " Cannon",
                BoltColor = def.PrimaryBoltColor,
                BoltSpeed = def.PrimaryBoltSpeed,
                BoltLength = def.PrimaryBoltLength,
                BoltRadius = def.PrimaryBoltRadius,
                IsExplosive = false
            };

            _secondaryRocketSpec = new WeaponDefinition
            {
                DisplayName = def.DisplayName + " Missile",
                BoltColor = new Color(1.0f, 0.56f, 0.14f),
                BoltSpeed = isSpaceMap ? 165f : 64f,
                BoltLength = isSpaceMap ? 2.8f : 1.25f,
                BoltRadius = isSpaceMap ? 0.18f : 0.10f,
                IsExplosive = true
            };

            BuildVehicleHierarchy();
            BuildEngineAudio();
            BuildBoardingPrompt();
            BuildCockpitHud();

            SnapToGroundAt(_homePosition, _homeRotation);
        }

        private void BuildVehicleHierarchy()
        {
            _visualRoot = new GameObject("VisualRoot");
            _visualRoot.transform.SetParent(transform, false);

            Bounds meshBounds = new Bounds(new Vector3(0f, 1.2f, 0f), new Vector3(2.2f, 1.6f, 4.0f));
            if (Definition.Model != null && Definition.Model.RenderMesh != null)
            {
                meshBounds = Definition.Model.RenderMesh.bounds;
                var modelGo = new GameObject(Definition.Model.Name);
                modelGo.transform.SetParent(_visualRoot.transform, false);
                // Shift mesh up so its bottom rests at y = 0 in VisualRoot space
                modelGo.transform.localPosition = new Vector3(-meshBounds.center.x, -meshBounds.min.y, -meshBounds.center.z * 0.15f);

                var mf = modelGo.AddComponent<MeshFilter>();
                mf.sharedMesh = Definition.Model.RenderMesh;

                var mr = modelGo.AddComponent<MeshRenderer>();
                mr.sharedMaterials = Definition.Model.Materials;
            }

            // Hull collider sized to model bounds for enemy blaster hits, boarding & explosion detection
            _hullCollider = gameObject.AddComponent<BoxCollider>();
            _hullCollider.center = new Vector3(0f, meshBounds.size.y * 0.5f, 0f);
            _hullCollider.size = new Vector3(
                Mathf.Clamp(meshBounds.size.x, 1.0f, 24.0f),
                Mathf.Clamp(meshBounds.size.y, 0.9f, 26.0f),
                Mathf.Clamp(meshBounds.size.z, 1.4f, 28.0f));

            // Seat anchor (1P cockpit pilot eye position)
            var seatGo = new GameObject("SeatAnchor");
            seatGo.transform.SetParent(_visualRoot.transform, false);
            seatGo.transform.localPosition = Definition.SeatLocalOffset;
            _seatAnchor = seatGo.transform;

            // Chase anchor (3P camera higher and behind the vehicle; parented to transform so horizon stays steady)
            _defaultChaseLocalOffset = Definition.HasBakedChaseOffset
                ? Definition.ChaseLocalOffset
                : ComputeDefaultChaseOffset(meshBounds);
            LoadSavedCameraOffsets();
            ApplySeatAndChaseOffsets();

            var chaseGo = new GameObject("ChaseAnchor");
            chaseGo.transform.SetParent(transform, false);
            chaseGo.transform.localPosition = _defaultChaseLocalOffset + _chaseUserDelta;
            _chaseAnchor = chaseGo.transform;
            _activeCamAnchor = _seatAnchor;

            // Muzzle hardpoints
            Vector3[] offsets = Definition.MuzzleLocalOffsets;
            if (offsets == null || offsets.Length == 0)
            {
                offsets = new[] { new Vector3(0f, meshBounds.size.y * 0.5f, meshBounds.extents.z + 0.4f) };
            }
            _muzzles = new Transform[offsets.Length];
            for (int i = 0; i < offsets.Length; i++)
            {
                var mGo = new GameObject($"Muzzle_{i}");
                mGo.transform.SetParent(_visualRoot.transform, false);
                mGo.transform.localPosition = offsets[i];
                _muzzles[i] = mGo.transform;
            }
        }

        private void BuildEngineAudio()
        {
            if (Definition.EngineLoopSound == null) return;
            _engineAudio = gameObject.AddComponent<AudioSource>();
            _engineAudio.clip = Definition.EngineLoopSound;
            _engineAudio.loop = true;
            _engineAudio.playOnAwake = false;
            _engineAudio.spatialBlend = 0.85f;
            _engineAudio.minDistance = 3f;
            _engineAudio.maxDistance = 55f;
            _engineAudio.volume = 0f;
        }

        private void BuildBoardingPrompt()
        {
            _promptRoot = new GameObject("BoardingPrompt");
            _promptRoot.transform.SetParent(transform, false);
            // Keep boarding prompt comfortably readable even for colossal walkers like the AT-AT
            float promptY = _hullCollider != null ? Mathf.Clamp(_hullCollider.size.y + 0.75f, 2.2f, 6.5f) : 2.5f;
            _promptRoot.transform.localPosition = new Vector3(0f, promptY, 0f);

            var textGo = new GameObject("PromptText");
            textGo.transform.SetParent(_promptRoot.transform, false);
            textGo.transform.localScale = Vector3.one * 0.022f;

            _promptText = textGo.AddComponent<TextMesh>();
            _promptText.anchor = TextAnchor.MiddleCenter;
            _promptText.alignment = TextAlignment.Center;
            _promptText.fontSize = 48;
            _promptText.color = new Color(0.45f, 0.92f, 1.0f);
            _promptText.text = $"{Definition.DisplayName}\n[Left Grip / F] Board";

            _promptRoot.SetActive(false);
        }

        private void BuildCockpitHud()
        {
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");

            _cockpitHudRoot = new GameObject("CockpitHUD");
            _cockpitHudRoot.transform.SetParent(_seatAnchor, false);
            _cockpitHudRoot.transform.localPosition = new Vector3(0f, -0.34f, 0.95f);
            _cockpitHudRoot.transform.localRotation = Quaternion.Euler(16f, 0f, 0f);

            // Subtle dark translucent backing plate
            var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bg.name = "HudBg";
            Destroy(bg.GetComponent<Collider>());
            bg.transform.SetParent(_cockpitHudRoot.transform, false);
            bg.transform.localScale = new Vector3(0.76f, 0.17f, 1f);
            var bgMr = bg.GetComponent<MeshRenderer>();
            bgMr.shadowCastingMode = ShadowCastingMode.Off;
            bgMr.material = new Material(unlit) { color = new Color(0.03f, 0.06f, 0.11f, 0.85f) };

            // Hull integrity bar
            var hpBg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            hpBg.name = "HpBg";
            Destroy(hpBg.GetComponent<Collider>());
            hpBg.transform.SetParent(_cockpitHudRoot.transform, false);
            hpBg.transform.localPosition = new Vector3(0f, 0.048f, -0.002f);
            hpBg.transform.localScale = new Vector3(0.46f, 0.022f, 1f);
            var hpBgMr = hpBg.GetComponent<MeshRenderer>();
            hpBgMr.shadowCastingMode = ShadowCastingMode.Off;
            hpBgMr.material = new Material(unlit) { color = new Color(0.10f, 0.14f, 0.20f) };

            var hpFill = GameObject.CreatePrimitive(PrimitiveType.Quad);
            hpFill.name = "HpFill";
            Destroy(hpFill.GetComponent<Collider>());
            hpFill.transform.SetParent(hpBg.transform, false);
            hpFill.transform.localPosition = new Vector3(0f, 0f, -0.002f);
            hpFill.transform.localScale = new Vector3(0.98f, 0.72f, 1f);
            var hpFillMr = hpFill.GetComponent<MeshRenderer>();
            hpFillMr.shadowCastingMode = ShadowCastingMode.Off;
            _hpBarMat = new Material(unlit) { color = new Color(0.18f, 0.95f, 0.45f) };
            hpFillMr.material = _hpBarMat;
            _hpBarFill = hpFill.transform;

            // Cockpit readout text
            var textGo = new GameObject("HudText");
            textGo.transform.SetParent(_cockpitHudRoot.transform, false);
            textGo.transform.localPosition = new Vector3(0f, -0.018f, -0.004f);
            textGo.transform.localScale = Vector3.one * 0.0055f;
            _cockpitHudText = textGo.AddComponent<TextMesh>();
            _cockpitHudText.anchor = TextAnchor.MiddleCenter;
            _cockpitHudText.alignment = TextAlignment.Center;
            _cockpitHudText.fontSize = 28;
            _cockpitHudText.color = new Color(0.75f, 0.95f, 1.0f);

            // Diegetic targeting pip projected 18m forward along nose axis
            _reticleGo = new GameObject("TargetingReticle");
            _reticleGo.transform.SetParent(_seatAnchor, false);
            _reticleGo.transform.localPosition = new Vector3(0f, 0f, 18f);
            var pip = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(pip.GetComponent<Collider>());
            pip.transform.SetParent(_reticleGo.transform, false);
            pip.transform.localScale = Vector3.one * 0.16f;
            var pipMr = pip.GetComponent<MeshRenderer>();
            pipMr.shadowCastingMode = ShadowCastingMode.Off;
            var pipMat = new Material(unlit);
            Color retCol = Definition.PrimaryBoltColor * 1.8f;
            pipMat.SetColor(BaseColorId, retCol);
            pipMat.color = retCol;
            pipMr.material = pipMat;

            // Space Battle 3D Target Lock diamond + predictive lead pip (world-space markers projected along sightline)
            _lockBracketGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _lockBracketGo.name = "SpaceTargetLockDiamond";
            Destroy(_lockBracketGo.GetComponent<Collider>());
            _lockBracketGo.transform.SetParent(transform, false);
            var lockMr = _lockBracketGo.GetComponent<MeshRenderer>();
            lockMr.shadowCastingMode = ShadowCastingMode.Off;
            lockMr.receiveShadows = false;
            var lockMat = new Material(unlit);
            Color lockCol = new Color(1.0f, 0.22f, 0.16f) * 2.0f;
            lockMat.SetColor(BaseColorId, lockCol);
            lockMat.color = lockCol;
            lockMr.material = lockMat;
            _lockBracketGo.SetActive(false);

            _leadPipGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _leadPipGo.name = "SpaceLeadPip";
            Destroy(_leadPipGo.GetComponent<Collider>());
            _leadPipGo.transform.SetParent(transform, false);
            var leadMr = _leadPipGo.GetComponent<MeshRenderer>();
            leadMr.shadowCastingMode = ShadowCastingMode.Off;
            leadMr.receiveShadows = false;
            var leadMat = new Material(unlit);
            Color leadCol = new Color(1.0f, 0.90f, 0.20f) * 2.2f;
            leadMat.SetColor(BaseColorId, leadCol);
            leadMat.color = leadCol;
            leadMr.material = leadMat;
            _leadPipGo.SetActive(false);

            _cockpitHudRoot.SetActive(false);
            _reticleGo.SetActive(false);
        }

        public void EnterVehicle(VRPlayerRig rig)
        {
            if (rig == null || _isDestroyed || IsOccupied) return;
            _pilot = rig;
            _boardDebounce = 0.55f;
            _prevLeftGrip = true;
            _prevCamToggleBtn = true;
            _velocity = Vector3.zero;
            _yaw = transform.eulerAngles.y;

            _isThirdPerson = _preferredThirdPerson;
            LoadSavedCameraOffsets();
            ApplyCameraViewMode();

            if (_promptRoot != null) _promptRoot.SetActive(false);
            if (_cockpitHudRoot != null) _cockpitHudRoot.SetActive(true);
            if (_reticleGo != null) _reticleGo.SetActive(true);

            rig.EnterVehicle(this, _activeCamAnchor, allowPitch: Definition.Archetype == VehicleArchetype.Starfighter);

            if (_engineAudio != null && !_engineAudio.isPlaying)
            {
                _engineAudio.volume = 0.30f;
                _engineAudio.pitch = 0.85f;
                _engineAudio.Play();
            }

            Debug.Log($"[SWBF2VR] Boarded vehicle: {Definition.DisplayName} ({Definition.Archetype}, cam={(_isThirdPerson ? "3P Chase" : "1P Cockpit")})");
        }

        public void ToggleCameraView()
        {
            _isThirdPerson = !_isThirdPerson;
            _preferredThirdPerson = _isThirdPerson;
            ApplyCameraViewMode();
            if (_pilot != null)
            {
                _pilot.SyncToVehicleSeat(_activeCamAnchor);
            }
            SendHaptic(UnityEngine.XR.XRNode.RightHand, 0.22f, 0.05f);
            Debug.Log($"[SWBF2VR] {Definition.DisplayName} camera -> {(_isThirdPerson ? "3P Chase" : "1P Cockpit")}");
        }

        public void ResetActiveCameraOffset()
        {
            if (_isThirdPerson) _chaseUserDelta = Vector3.zero;
            else _cockpitUserDelta = Vector3.zero;
            ApplySeatAndChaseOffsets();
            SaveCameraOffsets();
            Debug.Log($"[SWBF2VR] Reset {Definition.DisplayName} {(_isThirdPerson ? "3P" : "1P")} camera offset to default.");
        }

        private Vector3 ComputeDefaultChaseOffset(Bounds meshBounds)
        {
            switch (Definition.Archetype)
            {
                case VehicleArchetype.SpeederBike:
                    return new Vector3(0f, meshBounds.size.y + 1.45f, -4.6f);
                case VehicleArchetype.Walker:
                {
                    bool isAtrt = Definition.Id.IndexOf("oneman", StringComparison.OrdinalIgnoreCase) >= 0;
                    return isAtrt
                        ? new Vector3(0f, meshBounds.size.y + 1.75f, -5.8f)
                        : new Vector3(0f, meshBounds.size.y + 2.35f, -9.2f);
                }
                case VehicleArchetype.Starfighter:
                    return new Vector3(0f, meshBounds.size.y + 2.8f, -10.5f);
                default: // HoverTank
                    return new Vector3(0f, meshBounds.size.y + 2.4f, -8.5f);
            }
        }

        private void ApplySeatAndChaseOffsets()
        {
            if (_seatAnchor != null)
            {
                _seatAnchor.localPosition = Definition.SeatLocalOffset + _cockpitUserDelta;
            }
            if (_chaseAnchor != null)
            {
                _chaseAnchor.localPosition = _defaultChaseLocalOffset + _chaseUserDelta;
            }
        }

        private void ApplyCameraViewMode()
        {
            ApplySeatAndChaseOffsets();
            _activeCamAnchor = (_isThirdPerson && _chaseAnchor != null) ? _chaseAnchor : _seatAnchor;
            if (_cockpitHudRoot != null && _activeCamAnchor != null)
            {
                _cockpitHudRoot.transform.SetParent(_activeCamAnchor, false);
                _cockpitHudRoot.transform.localPosition = new Vector3(0f, -0.34f, 0.95f);
                _cockpitHudRoot.transform.localRotation = Quaternion.Euler(16f, 0f, 0f);
            }
        }

        private void UpdateChaseAnchorAntiClip()
        {
            if (!_isThirdPerson || _chaseAnchor == null || _seatAnchor == null) return;
            Vector3 desiredLocal = _defaultChaseLocalOffset + _chaseUserDelta;
            Vector3 origin = _seatAnchor.position;
            Vector3 desiredWorld = transform.TransformPoint(desiredLocal);
            Vector3 toChase = desiredWorld - origin;
            float dist = toChase.magnitude;
            if (dist > 0.2f && Physics.Raycast(origin, toChase / dist, out RaycastHit hit, dist, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!hit.collider.transform.IsChildOf(transform)
                    && hit.collider.GetComponentInParent<SoldierBot>() == null
                    && hit.collider.GetComponentInParent<VRPlayerRig>() == null)
                {
                    Vector3 safeWorld = hit.point - (toChase / dist) * 0.45f;
                    _chaseAnchor.position = safeWorld;
                    return;
                }
            }
            _chaseAnchor.localPosition = desiredLocal;
        }

        private string GetCamPrefKey(bool thirdPerson) => $"CFVR_VehCam_{Definition.Id}_{(thirdPerson ? "3P" : "1P")}";
        private string GetCamFinalPrefKey(bool thirdPerson) => $"CFVR_VehCamFinal_{Definition.Id}_{(thirdPerson ? "3P" : "1P")}";

        private void LoadSavedCameraOffsets()
        {
            if (Definition == null) return;
            EnsureCameraPrefVersion();
            _cockpitUserDelta = ReadVec3Pref(GetCamPrefKey(false));
            _chaseUserDelta = ReadVec3Pref(GetCamPrefKey(true));
        }

        private void EnsureCameraPrefVersion()
        {
            if (_cameraVersionChecked) return;
            _cameraVersionChecked = true;
            if (PlayerPrefs.GetInt("CFVR_VehCamVersion", 0) >= BakedCameraVersion) return;

            // Clear pre-bake user deltas once so newly baked defaults are not double-applied
            string[] allIds =
            {
                "imp_hover_speederbike", "rep_hover_barcspeeder", "cis_hover_stap",
                "rep_hover_fightertank", "imp_hover_fightertank", "all_hover_combatspeeder",
                "cis_hover_aat", "cis_tread_hailfire", "cis_tread_snailtank",
                "imp_walk_atst", "imp_walk_atat", "rep_walk_oneman_atst",
                "rep_walk_atte", "cis_walk_spider", "all_walk_tauntaun",
                "all_fly_xwing", "all_fly_ywing", "all_fly_awing", "all_fly_snowspeeder",
                "imp_fly_tiefighter", "imp_fly_tieinterceptor", "imp_fly_tiebomber", "imp_fly_trooptrans",
                "rep_fly_anakinstarfighter", "rep_fly_arc170fighter", "rep_fly_vwing", "rep_fly_gunship",
                "cis_fly_droidfighter", "cis_fly_tridroidfighter", "cis_fly_greviousfighter",
                "cis_fly_droidgunship", "cis_fly_maf"
            };
            foreach (string id in allIds)
            {
                foreach (string mode in new[] { "1P", "3P" })
                {
                    foreach (string prefix in new[] { "CFVR_VehCam_", "CFVR_VehCamFinal_" })
                    {
                        string k = $"{prefix}{id}_{mode}";
                        PlayerPrefs.DeleteKey(k + "_X");
                        PlayerPrefs.DeleteKey(k + "_Y");
                        PlayerPrefs.DeleteKey(k + "_Z");
                    }
                }
            }
            PlayerPrefs.SetInt("CFVR_VehCamVersion", BakedCameraVersion);
            PlayerPrefs.Save();
            Debug.Log($"[SWBF2VR] Upgraded vehicle camera prefs to baked version {BakedCameraVersion}.");
        }

        private void SaveCameraOffsets()
        {
            if (Definition == null) return;
            Vector3 final1P = Definition.SeatLocalOffset + _cockpitUserDelta;
            Vector3 final3P = _defaultChaseLocalOffset + _chaseUserDelta;
            WriteVec3Pref(GetCamPrefKey(false), _cockpitUserDelta);
            WriteVec3Pref(GetCamPrefKey(true), _chaseUserDelta);
            WriteVec3Pref(GetCamFinalPrefKey(false), final1P);
            WriteVec3Pref(GetCamFinalPrefKey(true), final3P);
            PlayerPrefs.Save();
            _camDirty = false;
            Debug.Log($"[SWBF2VR] Saved camera for {Definition.Id} ({Definition.DisplayName}): " +
                      $"1P=({final1P.x:F2}, {final1P.y:F2}, {final1P.z:F2}) | " +
                      $"3P=({final3P.x:F2}, {final3P.y:F2}, {final3P.z:F2})");
        }

        private static Vector3 ReadVec3Pref(string key)
        {
            if (!PlayerPrefs.HasKey(key + "_Y")) return Vector3.zero;
            return new Vector3(
                PlayerPrefs.GetFloat(key + "_X", 0f),
                PlayerPrefs.GetFloat(key + "_Y", 0f),
                PlayerPrefs.GetFloat(key + "_Z", 0f));
        }

        private static void WriteVec3Pref(string key, Vector3 v)
        {
            PlayerPrefs.SetFloat(key + "_X", v.x);
            PlayerPrefs.SetFloat(key + "_Y", v.y);
            PlayerPrefs.SetFloat(key + "_Z", v.z);
        }

        public void ExitVehicle(bool forceImmediate = false)
        {
            if (_pilot == null) return;

            VRPlayerRig leavingPilot = _pilot;
            _pilot = null;
            _boardDebounce = 0.55f;
            _velocity = Vector3.zero;
            CurrentSpeed = 0f;

            if (_cockpitHudRoot != null) _cockpitHudRoot.SetActive(false);
            if (_reticleGo != null) _reticleGo.SetActive(false);
            if (_lockBracketGo != null) _lockBracketGo.SetActive(false);
            if (_leadPipGo != null) _leadPipGo.SetActive(false);
            _activeSpaceLock = default;

            Vector3 exitPos = FindSafeExitPosition();
            Quaternion exitRot = Quaternion.Euler(0f, _yaw, 0f);
            leavingPilot.ExitVehicle(exitPos, exitRot);

            if (_engineAudio != null && _engineAudio.isPlaying)
            {
                _engineAudio.Stop();
            }

            // Gently settle starfighter if exited mid-air
            if (!forceImmediate && Definition.Archetype == VehicleArchetype.Starfighter)
            {
                _pitch = 0f;
                _visualBank = 0f;
                _visualPitch = 0f;
                SnapToGroundAt(transform.position, Quaternion.Euler(0f, _yaw, 0f));
            }
        }

        public void RepairHull(float amount)
        {
            if (_isDestroyed || amount <= 0f || Definition == null) return;
            CurrentHealth = Mathf.Min(Definition.MaxHealth, CurrentHealth + amount);
        }

        public void ApplyDamage(float damage, Vector3 hitPoint, int attackerTeam)
        {
            if (_isDestroyed || damage <= 0f) return;
            // Prevent player's own cannons from hitting their own hull
            if (IsOccupied && attackerTeam == 1) return;

            CurrentHealth = Mathf.Max(0f, CurrentHealth - damage);
            _boltPool?.SpawnImpactFlash(hitPoint, new Color(1.0f, 0.70f, 0.25f), 0.75f, 0.14f, withLight: false);

            if (IsOccupied)
            {
                SendHaptic(UnityEngine.XR.XRNode.LeftHand, 0.25f, 0.08f);
                SendHaptic(UnityEngine.XR.XRNode.RightHand, 0.25f, 0.08f);
            }

            if (CurrentHealth <= 0f)
            {
                DestroyVehicle();
            }
        }

        private void DestroyVehicle()
        {
            if (_isDestroyed) return;
            _isDestroyed = true;
            _respawnTimer = 20f;

            Vector3 boomPos = transform.position + Vector3.up * 1.2f;
            if (IsOccupied)
            {
                ExitVehicle(forceImmediate: true);
            }

            _boltPool?.TriggerExplosion(boomPos, ownerTeam: 0, fromPlayer: false, radius: 6.5f, maxDamage: 85f);

            if (_visualRoot != null) _visualRoot.SetActive(false);
            if (_hullCollider != null) _hullCollider.enabled = false;
            if (_promptRoot != null) _promptRoot.SetActive(false);
        }

        private void RespawnVehicle()
        {
            _isDestroyed = false;
            CurrentHealth = Definition.MaxHealth;
            _velocity = Vector3.zero;
            CurrentSpeed = 0f;
            _yaw = _homeRotation.eulerAngles.y;
            _pitch = 0f;
            _visualBank = 0f;
            _visualPitch = 0f;

            SnapToGroundAt(_homePosition, _homeRotation);
            if (_visualRoot != null) _visualRoot.SetActive(true);
            if (_hullCollider != null) _hullCollider.enabled = true;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            _boardDebounce = Mathf.Max(0f, _boardDebounce - dt);
            _primaryCooldown = Mathf.Max(0f, _primaryCooldown - dt);
            _secondaryCooldown = Mathf.Max(0f, _secondaryCooldown - dt);

            if (_isDestroyed)
            {
                _respawnTimer -= dt;
                if (_respawnTimer <= 0f) RespawnVehicle();
                return;
            }

            if (!IsOccupied)
            {
                UpdateIdleVisuals(dt);
                UpdateBoardingPrompt();
                return;
            }

            // Pause vehicle controls while VR Menu is open
            if (_menuUI != null && _menuUI.IsOpen)
            {
                UpdateChaseAnchorAntiClip();
                _pilot.SyncToVehicleSeat(_activeCamAnchor);
                UpdateEngineAudio(0f, false, dt);
                return;
            }

            bool xrActive = XRSettings.isDeviceActive;
            ReadPilotInput(
                xrActive,
                out Vector2 leftStick,
                out Vector2 rightStick,
                out bool primaryFire,
                out bool secondaryOrBoost,
                out bool exitPressed,
                out bool camTogglePressed,
                out bool camAdjustHeld,
                out Vector2 desktopCamNudge,
                out bool camResetPressed);

            if (exitPressed && _boardDebounce <= 0f)
            {
                if (_camDirty) SaveCameraOffsets();
                ExitVehicle();
                return;
            }

            if (camTogglePressed)
            {
                ToggleCameraView();
            }
            if (camResetPressed)
            {
                ResetActiveCameraOffset();
            }

            // Live camera height & distance fine-tuning (VR: hold Left X + Sticks; Desktop: I/K height, J/L distance)
            bool adjustingNow = camAdjustHeld || desktopCamNudge.sqrMagnitude > 0.001f;
            if (adjustingNow)
            {
                float dY = camAdjustHeld ? rightStick.y : desktopCamNudge.y;
                float dZ = camAdjustHeld ? leftStick.y : desktopCamNudge.x;
                float adjustRate = _isThirdPerson ? 3.8f : 1.4f;
                Vector3 delta = new Vector3(0f, dY * adjustRate * dt, dZ * adjustRate * dt);
                if (_isThirdPerson)
                {
                    _chaseUserDelta += delta;
                    _chaseUserDelta.y = Mathf.Clamp(_chaseUserDelta.y, -4.0f, 12.0f);
                    _chaseUserDelta.z = Mathf.Clamp(_chaseUserDelta.z, -16.0f, 6.0f);
                }
                else
                {
                    _cockpitUserDelta += delta;
                    _cockpitUserDelta.y = Mathf.Clamp(_cockpitUserDelta.y, -2.5f, 4.5f);
                    _cockpitUserDelta.z = Mathf.Clamp(_cockpitUserDelta.z, -4.0f, 3.5f);
                }
                ApplySeatAndChaseOffsets();
                _camDirty = true;
                // Hold movement steady while user holds Left X to dial in camera
                if (camAdjustHeld)
                {
                    leftStick = Vector2.zero;
                    rightStick = Vector2.zero;
                }
            }
            else if (_wasAdjustingCam && _camDirty)
            {
                SaveCameraOffsets();
            }
            _wasAdjustingCam = adjustingNow;

            switch (Definition.Archetype)
            {
                case VehicleArchetype.Starfighter:
                    UpdateStarfighterPhysics(leftStick, rightStick, secondaryOrBoost, dt);
                    break;
                case VehicleArchetype.Walker:
                    UpdateWalkerPhysics(leftStick, rightStick, dt);
                    break;
                case VehicleArchetype.SpeederBike:
                    UpdateSpeederBikePhysics(leftStick, rightStick, secondaryOrBoost, dt);
                    break;
                default:
                    UpdateHoverTankPhysics(leftStick, rightStick, dt);
                    break;
            }

            if (primaryFire && _primaryCooldown <= 0f)
            {
                FirePrimaryCannons(xrActive);
            }
            if (secondaryOrBoost && Definition.HasSecondaryRockets && _secondaryCooldown <= 0f)
            {
                FireSecondaryRocket(xrActive);
            }

            // Sync VR rig cleanly to active cockpit/chase anchor after vehicle movement
            UpdateChaseAnchorAntiClip();
            _pilot.SyncToVehicleSeat(_activeCamAnchor);
            UpdateSpaceTargetLock();
            UpdateCockpitHud();
            UpdateEngineAudio(CurrentSpeed / Mathf.Max(1f, Definition.MaxSpeed), secondaryOrBoost && !Definition.HasSecondaryRockets, dt);
        }

        private void UpdateIdleVisuals(float dt)
        {
            if (_visualRoot == null) return;
            if (Definition.Archetype != VehicleArchetype.Walker)
            {
                float bob = Mathf.Sin(Time.time * 2.0f + _homePosition.x) * 0.055f;
                _visualRoot.transform.localPosition = new Vector3(0f, bob, 0f);
                _visualRoot.transform.localRotation = Quaternion.Slerp(_visualRoot.transform.localRotation, Quaternion.identity, dt * 4f);
            }
            else
            {
                _visualRoot.transform.localPosition = Vector3.zero;
                _visualRoot.transform.localRotation = Quaternion.Slerp(_visualRoot.transform.localRotation, Quaternion.identity, dt * 4f);
            }
        }

        public float DistanceToBoard(Vector3 worldPos)
        {
            if (_hullCollider != null && _hullCollider.enabled)
            {
                Vector3 closest = _hullCollider.ClosestPoint(worldPos);
                Vector3 delta = closest - worldPos;
                delta.y *= 0.35f; // Tall walkers like AT-AT remain boardable from ground level beside their legs
                return delta.magnitude;
            }
            return Vector3.Distance(transform.position, worldPos);
        }

        private void UpdateBoardingPrompt()
        {
            if (_promptRoot == null || _manager == null) return;
            VRPlayerRig rig = _manager.PlayerRig;
            if (rig == null || rig.IsInVehicle || (_menuUI != null && _menuUI.IsOpen))
            {
                if (_promptRoot.activeSelf) _promptRoot.SetActive(false);
                return;
            }

            bool show = DistanceToBoard(rig.transform.position) <= 7.5f;
            if (_promptRoot.activeSelf != show) _promptRoot.SetActive(show);

            if (show)
            {
                Camera cam = rig.PlayerCamera != null ? rig.PlayerCamera : Camera.main;
                if (cam != null)
                {
                    Vector3 toCam = _promptRoot.transform.position - cam.transform.position;
                    toCam.y = 0f;
                    if (toCam.sqrMagnitude > 0.001f)
                    {
                        _promptRoot.transform.rotation = Quaternion.LookRotation(toCam.normalized, Vector3.up);
                    }
                }
            }
        }

        private void UpdateSpeederBikePhysics(Vector2 leftStick, Vector2 rightStick, bool boost, float dt)
        {
            float turnInput = Mathf.Abs(rightStick.x) > 0.1f ? rightStick.x : leftStick.x * 0.7f;
            _yaw += turnInput * Definition.TurnSpeed * dt;
            transform.rotation = Quaternion.Euler(0f, _yaw, 0f);

            float targetSpeed = leftStick.y * (boost ? Definition.BoostSpeed : Definition.MaxSpeed);
            if (boost && leftStick.y > 0.1f) targetSpeed = Mathf.Max(targetSpeed, Definition.BoostSpeed * 0.85f);
            Vector3 desiredVel = transform.forward * targetSpeed + transform.right * (leftStick.x * 5f);
            _velocity = Vector3.Lerp(_velocity, desiredVel, dt * 4.2f);

            MoveGroundVehicleWithCollision(_velocity * dt, Definition.HoverHeight, dt);
            CurrentSpeed = new Vector3(_velocity.x, 0f, _velocity.z).magnitude;

            // Agile banking lean on visual root (VR horizon stays level!)
            float targetBank = -turnInput * 24f;
            float targetPitch = Mathf.Clamp(leftStick.y * 6f, -6f, 8f);
            _visualBank = Mathf.Lerp(_visualBank, targetBank, dt * 7f);
            _visualPitch = Mathf.Lerp(_visualPitch, targetPitch, dt * 6f);
            float hoverBob = Mathf.Sin(Time.time * 3.5f) * 0.045f;
            _visualRoot.transform.localPosition = new Vector3(0f, hoverBob, 0f);
            _visualRoot.transform.localRotation = Quaternion.Euler(_visualPitch, 0f, _visualBank);
        }

        private void UpdateHoverTankPhysics(Vector2 leftStick, Vector2 rightStick, float dt)
        {
            float turnInput = rightStick.x;
            _yaw += turnInput * Definition.TurnSpeed * dt;
            transform.rotation = Quaternion.Euler(0f, _yaw, 0f);

            Vector3 desiredVel = transform.forward * (leftStick.y * Definition.MaxSpeed)
                               + transform.right * (leftStick.x * Definition.MaxSpeed * 0.72f);
            _velocity = Vector3.Lerp(_velocity, desiredVel, dt * 3.5f);

            MoveGroundVehicleWithCollision(_velocity * dt, Definition.HoverHeight, dt);
            CurrentSpeed = new Vector3(_velocity.x, 0f, _velocity.z).magnitude;

            float targetBank = -leftStick.x * 7f - turnInput * 5f;
            float targetPitch = leftStick.y * 4.5f;
            _visualBank = Mathf.Lerp(_visualBank, targetBank, dt * 5f);
            _visualPitch = Mathf.Lerp(_visualPitch, targetPitch, dt * 5f);
            float hoverBob = Mathf.Sin(Time.time * 2.4f) * 0.06f;
            _visualRoot.transform.localPosition = new Vector3(0f, hoverBob, 0f);
            _visualRoot.transform.localRotation = Quaternion.Euler(_visualPitch, 0f, _visualBank);
        }

        private void UpdateWalkerPhysics(Vector2 leftStick, Vector2 rightStick, float dt)
        {
            float turnInput = Mathf.Abs(rightStick.x) > 0.1f ? rightStick.x : leftStick.x * 0.8f;
            _yaw += turnInput * Definition.TurnSpeed * dt;
            transform.rotation = Quaternion.Euler(0f, _yaw, 0f);

            Vector3 desiredVel = transform.forward * (leftStick.y * Definition.MaxSpeed);
            _velocity = Vector3.Lerp(_velocity, desiredVel, dt * 6.5f);

            MoveGroundVehicleWithCollision(_velocity * dt, Definition.HoverHeight, dt);
            CurrentSpeed = new Vector3(_velocity.x, 0f, _velocity.z).magnitude;

            // Rhythmic AT-ST / AT-RT walker stride bob + authentic footstep SFX
            if (CurrentSpeed > 0.6f)
            {
                float strideFreq = Definition.Id.Contains("oneman") ? 6.2f : 3.8f;
                _walkerStridePhase += dt * strideFreq * Mathf.Clamp(CurrentSpeed / Definition.MaxSpeed, 0.4f, 1.3f);
                int half = Mathf.FloorToInt(_walkerStridePhase / Mathf.PI);
                if (half != _lastStrideHalf)
                {
                    _lastStrideHalf = half;
                    AudioClip step = WeaponArsenalLoader.PickRandom(Definition.FootstepSounds);
                    if (step != null)
                    {
                        BlasterBoltPool.PlayOneShot3D(transform.position, step, volume: 0.72f, minDist: 4f, maxDist: 65f, pitch: UnityEngine.Random.Range(0.92f, 1.06f));
                    }
                    SendHaptic(UnityEngine.XR.XRNode.LeftHand, 0.12f, 0.05f);
                }

                float bobY = Mathf.Abs(Mathf.Sin(_walkerStridePhase)) * 0.14f;
                float swayZ = Mathf.Sin(_walkerStridePhase) * 2.2f;
                _visualRoot.transform.localPosition = new Vector3(0f, bobY, 0f);
                _visualRoot.transform.localRotation = Quaternion.Euler(0f, 0f, swayZ);
            }
            else
            {
                _visualRoot.transform.localPosition = Vector3.Lerp(_visualRoot.transform.localPosition, Vector3.zero, dt * 6f);
                _visualRoot.transform.localRotation = Quaternion.Slerp(_visualRoot.transform.localRotation, Quaternion.identity, dt * 6f);
            }
        }

        private void UpdateStarfighterPhysics(Vector2 leftStick, Vector2 rightStick, bool boost, float dt)
        {
            // Yaw from right stick X, Pitch from right stick Y (wider pitch & higher speed in Space Battles)
            _yaw += rightStick.x * Definition.TurnSpeed * dt;
            float maxPitch = _isSpaceMap ? 72f : 38f;
            float pitchInput = (InvertFlightPitch ? 1f : -1f) * rightStick.y;
            if (Mathf.Abs(pitchInput) > 0.08f)
            {
                _pitch = Mathf.Clamp(_pitch + pitchInput * (_isSpaceMap ? 68f : 52f) * dt, -maxPitch, maxPitch);
            }
            else if (!_isSpaceMap)
            {
                // Auto-level pitch gently over planetary terrain for VR comfort
                _pitch = Mathf.Lerp(_pitch, 0f, dt * 1.4f);
            }

            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);

            float maxCruise = _isSpaceMap ? Mathf.Max(Definition.MaxSpeed * 2.4f, 88f) : Definition.MaxSpeed;
            float maxBoost = _isSpaceMap ? Mathf.Max(Definition.BoostSpeed * 3.0f, 185f) : Definition.BoostSpeed;
            float idleCruise = _isSpaceMap ? 22f : 10f;

            // Smooth throttle: forward/boost/reverse so takeoff out of a capital ship hangar is effortless
            float speedMag;
            if (boost)
            {
                speedMag = maxBoost;
            }
            else if (leftStick.y > 0.08f)
            {
                speedMag = Mathf.Lerp(idleCruise, maxCruise, leftStick.y);
            }
            else if (leftStick.y < -0.15f)
            {
                speedMag = Mathf.Lerp(idleCruise, -10f, -leftStick.y);
            }
            else
            {
                speedMag = idleCruise;
            }

            Vector3 desiredVel = transform.forward * speedMag + transform.right * (leftStick.x * (_isSpaceMap ? 22f : 12f));
            _velocity = Vector3.Lerp(_velocity, desiredVel, dt * 3.0f);

            Vector3 nextPos = transform.position + _velocity * dt;

            // Obstacle collision check (tighter radius on space maps so launching out of hangars never catches the ceiling)
            float radius = _isSpaceMap ? 1.55f : 2.2f;
            Vector3 moveDir = _velocity.sqrMagnitude > 0.01f ? _velocity.normalized : transform.forward;
            float moveDist = _velocity.magnitude * dt;
            if (moveDist > 0.001f && Physics.SphereCast(transform.position + Vector3.up * 0.8f, radius, moveDir, out RaycastHit wallHit, moveDist + 0.85f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!wallHit.collider.transform.IsChildOf(transform) && wallHit.collider.GetComponentInParent<SoldierBot>() == null)
                {
                    Vector3 slide = Vector3.ProjectOnPlane(_velocity, wallHit.normal);
                    nextPos = transform.position + slide * dt + wallHit.normal * 0.35f;
                    _velocity = slide * 0.65f;
                }
            }

            // Ground / hangar deck cushion (in space, only applies when directly above a hangar deck; open space has full 3D freedom)
            if (TrySampleGroundY(nextPos, out float groundY))
            {
                float minFlightY = groundY + (_isSpaceMap ? 1.35f : Definition.HoverHeight);
                if (nextPos.y < minFlightY)
                {
                    nextPos.y = Mathf.Lerp(nextPos.y, minFlightY, dt * 10f);
                    if (_pitch > 2f) _pitch = Mathf.Lerp(_pitch, 0f, dt * 6f);
                }
            }

            float maxAltitude = _homePosition.y + (_isSpaceMap ? 1600f : 85f);
            float minAltitude = _homePosition.y - (_isSpaceMap ? 1600f : 120f);
            if (nextPos.y > maxAltitude)
            {
                nextPos.y = maxAltitude;
                if (_pitch < -2f) _pitch = Mathf.Lerp(_pitch, 0f, dt * 6f);
            }
            else if (nextPos.y < minAltitude)
            {
                nextPos.y = minAltitude;
                if (_pitch > 2f) _pitch = Mathf.Lerp(_pitch, 0f, dt * 6f);
            }

            // Soft horizontal boundary (4.5 km sector radius on Space Battles so you can fly between both capital ships!)
            float maxRadius = _isSpaceMap ? 4500f : 260f;
            Vector3 horizFromHome = nextPos - _homePosition;
            horizFromHome.y = 0f;
            if (horizFromHome.magnitude > maxRadius)
            {
                Vector3 pullIn = -horizFromHome.normalized;
                nextPos += pullIn * (horizFromHome.magnitude - maxRadius);
            }

            transform.position = nextPos;
            CurrentSpeed = _velocity.magnitude;

            // Visual wing banking (VR horizon stays steady while wings roll cleanly)
            float targetBank = -rightStick.x * 32f - leftStick.x * 16f;
            _visualBank = Mathf.Lerp(_visualBank, targetBank, dt * 6f);
            _visualRoot.transform.localPosition = Vector3.zero;
            _visualRoot.transform.localRotation = Quaternion.Euler(0f, 0f, _visualBank);
        }

        private void MoveGroundVehicleWithCollision(Vector3 horizontalDelta, float targetHover, float dt)
        {
            Vector3 flatDelta = new Vector3(horizontalDelta.x, 0f, horizontalDelta.z);
            float dist = flatDelta.magnitude;
            Vector3 nextPos = transform.position;

            if (dist > 0.0005f)
            {
                Vector3 dir = flatDelta / dist;
                float probeRadius = Mathf.Clamp(_hullCollider.size.x * 0.42f, 0.55f, 1.8f);
                Vector3 castOrigin = transform.position + Vector3.up * Mathf.Max(1.1f, _hullCollider.size.y * 0.45f);

                if (Physics.SphereCast(castOrigin, probeRadius, dir, out RaycastHit hit, dist + 0.45f, ~0, QueryTriggerInteraction.Ignore)
                    && !hit.collider.transform.IsChildOf(transform)
                    && hit.collider.GetComponentInParent<SoldierBot>() == null
                    && hit.collider.GetComponentInParent<VRPlayerRig>() == null
                    && hit.normal.y < 0.55f)
                {
                    // Slide smoothly along walls/buildings
                    Vector3 slide = Vector3.ProjectOnPlane(flatDelta, hit.normal);
                    slide.y = 0f;
                    nextPos += slide * 0.75f;
                    _velocity = Vector3.ProjectOnPlane(_velocity, hit.normal) * 0.7f;
                }
                else
                {
                    nextPos += flatDelta;
                }
            }

            if (TrySampleGroundY(nextPos, out float groundY))
            {
                float desiredY = groundY + targetHover;
                // Smoothly climb ramps/hills and drop over bumps
                nextPos.y = Mathf.Lerp(transform.position.y, desiredY, Mathf.Clamp01(dt * 10f));
            }

            transform.position = nextPos;
        }

        private void FirePrimaryCannons(bool xrActive)
        {
            _primaryCooldown = Definition.PrimaryShotDelay;
            if (_boltPool == null || _muzzles == null || _muzzles.Length == 0) return;

            Vector3 aimPoint = ComputeAimPoint();

            // Fire pair on 4-gun TIE Interceptor, or alternate left/right barrels on twin-gun vehicles
            int shotsThisBurst = _muzzles.Length >= 4 ? 2 : 1;
            for (int s = 0; s < shotsThisBurst; s++)
            {
                Transform muzzle = _muzzles[_muzzleIdx % _muzzles.Length];
                _muzzleIdx++;
                Vector3 origin = muzzle.position;
                Vector3 dir = (aimPoint - origin).normalized;

                _boltPool.FireBolt(origin, dir, _primaryBoltSpec, ownerTeam: 1, damage: Definition.PrimaryDamage, fromPlayer: true);
                _boltPool.SpawnImpactFlash(origin, Definition.PrimaryBoltColor, 0.42f, 0.06f, withLight: false);
            }

            if (Definition.PrimaryFireSound != null)
            {
                BlasterBoltPool.PlayOneShot3D(transform.position + transform.forward * 1.5f, Definition.PrimaryFireSound,
                    volume: 0.78f, minDist: 4f, maxDist: 85f, pitch: UnityEngine.Random.Range(0.95f, 1.05f));
            }
            if (xrActive) SendHaptic(UnityEngine.XR.XRNode.RightHand, 0.28f, 0.05f);
        }

        private void FireSecondaryRocket(bool xrActive)
        {
            _secondaryCooldown = Definition.SecondaryCooldown;
            if (_boltPool == null || _muzzles == null || _muzzles.Length == 0) return;

            Transform muzzle = _muzzles[_muzzleIdx % _muzzles.Length];
            _muzzleIdx++;
            Vector3 origin = muzzle.position;
            Vector3 dir = (ComputeAimPoint() - origin).normalized;

            _boltPool.FireBolt(origin, dir, _secondaryRocketSpec, ownerTeam: 1, damage: 170f, fromPlayer: true);
            _boltPool.SpawnImpactFlash(origin, new Color(1.0f, 0.65f, 0.2f), 0.7f, 0.10f, withLight: true);

            AudioClip sfx = Definition.SecondaryFireSound ?? Definition.PrimaryFireSound;
            if (sfx != null)
            {
                BlasterBoltPool.PlayOneShot3D(origin, sfx, volume: 0.85f, minDist: 4f, maxDist: 90f, pitch: UnityEngine.Random.Range(0.94f, 1.04f));
            }
            if (xrActive) SendHaptic(UnityEngine.XR.XRNode.LeftHand, 0.45f, 0.10f);
        }

        private Vector3 ComputeAimPoint()
        {
            Vector3 aimOrigin = _seatAnchor.position;
            Vector3 aimDir = transform.forward;

            // Gentle HMD look-convergence within 18 degrees of nose so VR aiming feels natural
            Camera cam = _pilot != null && _pilot.PlayerCamera != null ? _pilot.PlayerCamera : Camera.main;
            if (cam != null)
            {
                Vector3 camFwd = cam.transform.forward;
                if (Vector3.Angle(transform.forward, camFwd) <= 18f)
                {
                    aimDir = camFwd;
                }
            }

            // In Space Battles, converge onto the locked enemy fighter's predictive lead point or subsystem
            if (_isSpaceMap && _activeSpaceLock.HasTarget)
            {
                Vector3 toLead = (_activeSpaceLock.LeadPosition - aimOrigin).normalized;
                if (Vector3.Angle(aimDir, toLead) <= 16f)
                {
                    return _activeSpaceLock.LeadPosition;
                }
            }

            // Subtle target lock assist toward enemy bots inside an 8-degree cone
            if (_conquest != null && _conquest.TryFindEnemyInCone(aimOrigin, aimDir, 130f, 8f, out Vector3 enemyPt))
            {
                return enemyPt;
            }

            float maxCast = _isSpaceMap ? 1200f : 160f;
            if (Physics.Raycast(aimOrigin + aimDir * 3.5f, aimDir, out RaycastHit hit, maxCast, ~0, QueryTriggerInteraction.Ignore))
            {
                return hit.point;
            }
            return aimOrigin + aimDir * (_isSpaceMap ? 900f : 140f);
        }

        private void UpdateSpaceTargetLock()
        {
            if (!_isSpaceMap || Definition.Archetype != VehicleArchetype.Starfighter)
            {
                _activeSpaceLock = default;
                if (_lockBracketGo != null && _lockBracketGo.activeSelf) _lockBracketGo.SetActive(false);
                if (_leadPipGo != null && _leadPipGo.activeSelf) _leadPipGo.SetActive(false);
                return;
            }

            if (_spaceBattle == null) _spaceBattle = FindFirstObjectByType<SpaceBattleManager>();
            if (_spaceBattle == null || !_spaceBattle.IsSpaceBattleActive)
            {
                _activeSpaceLock = default;
                return;
            }

            Vector3 eye = _activeCamAnchor != null ? _activeCamAnchor.position : _seatAnchor.position;
            _activeSpaceLock = _spaceBattle.FindPilotTargetLock(eye, transform.forward, Definition.PrimaryBoltSpeed);

            if (_activeSpaceLock.HasTarget)
            {
                // Project glowing 3D lock diamond & predictive lead pip at 24m along the sightline so they never clip behind hulls
                Vector3 dirToTarget = (_activeSpaceLock.TargetPosition - eye).normalized;
                if (_lockBracketGo != null)
                {
                    _lockBracketGo.SetActive(true);
                    _lockBracketGo.transform.position = eye + dirToTarget * 24f;
                    _lockBracketGo.transform.rotation = Quaternion.LookRotation(dirToTarget) * Quaternion.Euler(45f, 45f, Time.time * 90f);
                    _lockBracketGo.transform.localScale = Vector3.one * (_activeSpaceLock.IsSubsystem ? 0.65f : 0.48f);
                }

                bool showLead = !_activeSpaceLock.IsSubsystem && Vector3.SqrMagnitude(_activeSpaceLock.LeadPosition - _activeSpaceLock.TargetPosition) > 4f;
                if (_leadPipGo != null)
                {
                    _leadPipGo.SetActive(showLead);
                    if (showLead)
                    {
                        Vector3 dirToLead = (_activeSpaceLock.LeadPosition - eye).normalized;
                        _leadPipGo.transform.position = eye + dirToLead * 22f;
                        _leadPipGo.transform.localScale = Vector3.one * 0.32f;
                    }
                }
            }
            else
            {
                if (_lockBracketGo != null && _lockBracketGo.activeSelf) _lockBracketGo.SetActive(false);
                if (_leadPipGo != null && _leadPipGo.activeSelf) _leadPipGo.SetActive(false);
            }
        }

        private void UpdateCockpitHud()
        {
            if (_cockpitHudText == null) return;
            float hpPct = Mathf.Clamp01(CurrentHealth / Mathf.Max(1f, Definition.MaxHealth));
            if (_hpBarFill != null)
            {
                _hpBarFill.localScale = new Vector3(Mathf.Max(0.01f, 0.98f * hpPct), 0.72f, 1f);
                _hpBarFill.localPosition = new Vector3(-0.49f * (1f - hpPct), 0f, -0.002f);
            }
            if (_hpBarMat != null)
            {
                Color c = hpPct > 0.5f
                    ? new Color(0.18f, 0.95f, 0.45f)
                    : (hpPct > 0.25f ? new Color(1.0f, 0.75f, 0.15f) : new Color(1.0f, 0.22f, 0.18f));
                _hpBarMat.SetColor(BaseColorId, c);
                _hpBarMat.color = c;
            }

            int kmh = Mathf.RoundToInt(CurrentSpeed * 3.6f);
            string secLabel = Definition.HasSecondaryRockets
                ? (_secondaryCooldown <= 0.05f ? "RKT READY" : $"RKT {_secondaryCooldown:F1}s")
                : "LT: BOOST";
            string camTag = _isThirdPerson ? "3P CHASE" : "1P COCKPIT";
            Vector3 activePos = _isThirdPerson ? (_defaultChaseLocalOffset + _chaseUserDelta) : (Definition.SeatLocalOffset + _cockpitUserDelta);
            string lockLine = _activeSpaceLock.HasTarget
                ? $"  |  LOCK: {_activeSpaceLock.Label.ToUpperInvariant()} {Mathf.RoundToInt(_activeSpaceLock.Distance)}M ({Mathf.RoundToInt(_activeSpaceLock.HealthFraction * 100f)}%)"
                : string.Empty;
            _cockpitHudText.text =
                $"{Definition.DisplayName.ToUpperInvariant()}  |  HULL {Mathf.RoundToInt(hpPct * 100f)}%  |  {camTag}{lockLine}\n" +
                $"{kmh} KM/H  |  {secLabel}  |  B/C: CAM  |  L-GRIP/F: EXIT";
        }

        private void UpdateEngineAudio(float normalizedSpeed, bool boosting, float dt)
        {
            if (_engineAudio == null) return;
            float targetVol = IsOccupied ? Mathf.Lerp(0.28f, 0.58f, Mathf.Clamp01(normalizedSpeed)) : 0f;
            float targetPitch = Mathf.Lerp(0.82f, boosting ? 1.48f : 1.25f, Mathf.Clamp01(normalizedSpeed));
            _engineAudio.volume = Mathf.Lerp(_engineAudio.volume, targetVol, dt * 5f);
            _engineAudio.pitch = Mathf.Lerp(_engineAudio.pitch, targetPitch, dt * 5f);
        }

        private void ReadPilotInput(
            bool xrActive,
            out Vector2 leftStick,
            out Vector2 rightStick,
            out bool primaryFire,
            out bool secondaryOrBoost,
            out bool exitPressed,
            out bool camTogglePressed,
            out bool camAdjustHeld,
            out Vector2 desktopCamNudge,
            out bool camResetPressed)
        {
            leftStick = Vector2.zero;
            rightStick = Vector2.zero;
            primaryFire = false;
            secondaryOrBoost = false;
            exitPressed = false;
            camTogglePressed = false;
            camAdjustHeld = false;
            desktopCamNudge = Vector2.zero;
            camResetPressed = false;

            if (xrActive)
            {
                var left = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
                if (left.isValid)
                {
                    if (left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 ls))
                        leftStick = ls.magnitude > 0.10f ? ls : Vector2.zero;
                    if (left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float lt))
                        secondaryOrBoost = lt > 0.55f;
                    if (left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primaryButton, out bool xBtn) && xBtn)
                        camAdjustHeld = true;
                    bool gripNow = left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.grip, out float lg) && lg > 0.70f;
                    if (gripNow && !_prevLeftGrip) exitPressed = true;
                    _prevLeftGrip = gripNow;
                }

                var right = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.RightHand);
                if (right.isValid)
                {
                    if (right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 rs))
                        rightStick = rs.magnitude > 0.10f ? rs : Vector2.zero;
                    if (right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float rt))
                        primaryFire = rt > 0.55f;
                    bool bNow = right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.secondaryButton, out bool bBtn) && bBtn;
                    if (bNow && !_prevCamToggleBtn) camTogglePressed = true;
                    _prevCamToggleBtn = bNow;
                    if (camAdjustHeld && right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primaryButton, out bool aBtn) && aBtn)
                        camResetPressed = true;
                }
            }
            else
            {
                Keyboard kb = Keyboard.current;
                if (kb != null)
                {
                    float fwd = (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f);
                    float strafe = (kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f);
                    leftStick = new Vector2(strafe, fwd);

                    float yawIn = (kb.eKey.isPressed || kb.rightArrowKey.isPressed ? 1f : 0f)
                                - (kb.qKey.isPressed || kb.leftArrowKey.isPressed ? 1f : 0f);
                    float pitchIn = (kb.downArrowKey.isPressed || kb.spaceKey.isPressed ? -0.7f : 0f)
                                  + (kb.upArrowKey.isPressed || kb.leftCtrlKey.isPressed ? 0.7f : 0f);
                    rightStick = new Vector2(yawIn, pitchIn);

                    if (kb.leftShiftKey.isPressed) secondaryOrBoost = true;
                    if (kb.fKey.wasPressedThisFrame) exitPressed = true;
                    if (kb.cKey.wasPressedThisFrame) camTogglePressed = true;
                    if (kb.digit0Key.wasPressedThisFrame) camResetPressed = true;

                    float camUpDown = (kb.iKey.isPressed ? 1f : 0f) - (kb.kKey.isPressed ? 1f : 0f);
                    float camFwdBack = (kb.lKey.isPressed ? 1f : 0f) - (kb.jKey.isPressed ? 1f : 0f);
                    desktopCamNudge = new Vector2(camFwdBack, camUpDown);
                }

                Mouse mouse = Mouse.current;
                if (mouse != null)
                {
                    if (mouse.leftButton.isPressed) primaryFire = true;
                    if (mouse.rightButton.isPressed) secondaryOrBoost = true;
                    Vector2 delta = mouse.delta.ReadValue();
                    if (Mathf.Abs(delta.x) > 0.1f) rightStick.x = Mathf.Clamp(rightStick.x + delta.x * 0.08f, -1f, 1f);
                    if (Mathf.Abs(delta.y) > 0.1f) rightStick.y = Mathf.Clamp(rightStick.y - delta.y * 0.06f, -1f, 1f);
                }
            }
        }

        private void SnapToGroundAt(Vector3 pos, Quaternion rot)
        {
            float hover = Definition.Archetype == VehicleArchetype.Starfighter ? 0.65f : Definition.HoverHeight;
            if (TrySampleGroundY(pos, out float groundY))
            {
                pos.y = groundY + hover;
            }
            transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, rot.eulerAngles.y, 0f));
        }

        private bool TrySampleGroundY(Vector3 pos, out float groundY)
        {
            groundY = pos.y;
            float bestY = float.MinValue;
            bool found = false;

            RaycastHit[] hits = Physics.RaycastAll(pos + Vector3.up * 8f, Vector3.down, 60f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i].collider;
                if (col == null || col.transform.IsChildOf(transform)) continue;
                if (col.GetComponentInParent<SoldierBot>() != null) continue;
                if (col.GetComponentInParent<VRPlayerRig>() != null) continue;
                if (hits[i].normal.y < 0.45f) continue;

                // Pick highest valid floor below (pos.y + 3.5m) so we don't snap up onto roofs above us
                if (hits[i].point.y <= pos.y + 3.5f && hits[i].point.y > bestY)
                {
                    bestY = hits[i].point.y;
                    found = true;
                }
            }

            if (found)
            {
                groundY = bestY;
                return true;
            }
            return false;
        }

        private Vector3 FindSafeExitPosition()
        {
            float sideOffset = (_hullCollider != null ? _hullCollider.size.x * 0.5f : 1.5f) + 1.4f;
            Vector3[] offsets =
            {
                -transform.right * sideOffset,
                transform.right * sideOffset,
                -transform.forward * (sideOffset + 1.2f),
                transform.forward * (sideOffset + 1.2f)
            };

            for (int i = 0; i < offsets.Length; i++)
            {
                Vector3 candidate = transform.position + offsets[i];
                if (TrySampleGroundY(candidate, out float gy))
                {
                    return new Vector3(candidate.x, gy + 0.15f, candidate.z);
                }
            }

            if (TrySampleGroundY(transform.position, out float centerY))
            {
                return new Vector3(transform.position.x, centerY + 0.25f, transform.position.z);
            }
            return transform.position + Vector3.up * 0.5f;
        }

        private static void SendHaptic(UnityEngine.XR.XRNode node, float amplitude, float duration)
        {
            var dev = InputDevices.GetDeviceAtXRNode(node);
            if (dev.isValid && dev.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
            {
                dev.SendHapticImpulse(0, amplitude, duration);
            }
        }
    }
}
