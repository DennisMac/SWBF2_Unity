using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using SWBF2VR.Conquest;
using SWBF2VR.Core;
using SWBF2VR.Loader;
using SWBF2VR.UI;

namespace SWBF2VR.Vehicles
{
    /// <summary>
    /// Spawns and manages authentic SWBF2 vehicles across any loaded map:
    /// reads real com_item_vehicle_spawn pads from the map LVL, guarantees nearby starter
    /// vehicles near the player's starting spawn, handles Left Grip / F boarding proximity,
    /// and exposes on-demand vehicle spawning for the VR Menu.
    /// </summary>
    public class VehicleManager : MonoBehaviour
    {
        public VRPlayerRig PlayerRig;
        public BlasterBoltPool BoltPool;
        public VRBlasterSystem BlasterSystem;
        public ConquestManager Conquest;
        public VRMenuUI MenuUI;

        public IReadOnlyList<VRVehicleController> ActiveVehicles => _vehicles;

        private const int MaxMapPadVehicles = 6;
        private const float BoardRangeMeters = 5.8f;

        private readonly List<VRVehicleController> _vehicles = new List<VRVehicleController>();
        private GameObject _vehiclesRoot;
        private bool _prevLeftGrip;
        private int _menuSpawnCycleIndex;
        private bool _isSpaceMap;

        public string NextMenuVehicleName
        {
            get
            {
                WeaponArsenalLoader arsenal = BlasterSystem != null ? BlasterSystem.Arsenal : null;
                if (arsenal == null || arsenal.Vehicles.Count == 0) return "Vehicle";
                return arsenal.Vehicles[_menuSpawnCycleIndex % arsenal.Vehicles.Count].DisplayName;
            }
        }

        public void SpawnVehiclesForWorld(LoadedWorldResult world, SwbfEra era)
        {
            ClearVehicles();
            if (world == null) return;
            _isSpaceMap = world.IsSpaceMap;

            ResolveRefs();
            WeaponArsenalLoader arsenal = BlasterSystem != null ? BlasterSystem.Arsenal : null;
            if (arsenal == null || arsenal.Vehicles.Count == 0)
            {
                Debug.LogWarning("[SWBF2VR] VehicleManager: no vehicle models loaded in arsenal.");
                return;
            }

            _vehiclesRoot = new GameObject("SWBF2_Vehicles");

            // 1. Spawn authentic vehicles from the map's real com_item_vehicle_spawn pads
            if (world.VehicleSpawns != null && world.VehicleSpawns.Count > 0)
            {
                // Sort pads by distance to player so the closest iconic pads are always populated first
                Vector3 playerPos = PlayerRig != null ? PlayerRig.transform.position : world.SuggestedSpawnPoint;
                var sortedPads = new List<VehicleSpawnInfo>(world.VehicleSpawns);
                sortedPads.Sort((a, b) =>
                    Vector3.SqrMagnitude(a.Position - playerPos).CompareTo(Vector3.SqrMagnitude(b.Position - playerPos)));

                int spawnedFromPads = 0;
                for (int i = 0; i < sortedPads.Count && spawnedFromPads < MaxMapPadVehicles; i++)
                {
                    VehicleSpawnInfo pad = sortedPads[i];
                    string rawClass = PickClassNameForEra(pad, era);
                    VehicleDefinition def = _isSpaceMap
                        ? PickSpaceStarfighter(arsenal, rawClass, era, spawnedFromPads)
                        : arsenal.ResolveVehicleForClassName(rawClass, era);
                    if (def == null) continue;

                    if (!TryFindGround(pad.Position, out Vector3 groundedPos))
                    {
                        continue;
                    }

                    SpawnVehicle(def, groundedPos, pad.Rotation);
                    spawnedFromPads++;
                }
            }

            // 2. Guarantee at least 1-2 starter vehicles within easy walking distance of player spawn
            EnsureStarterVehiclesNearPlayer(arsenal, era);

            Debug.Log($"[SWBF2VR] VehicleManager spawned {_vehicles.Count} vehicles for '{world.WorldName}' ({era}, space={_isSpaceMap}).");
        }

        private static VehicleDefinition PickSpaceStarfighter(WeaponArsenalLoader arsenal, string rawClass, SwbfEra era, int index)
        {
            if (!string.IsNullOrEmpty(rawClass))
            {
                VehicleDefinition exact = arsenal.ResolveVehicleForClassName(rawClass, era);
                if (exact != null && exact.Archetype == VehicleArchetype.Starfighter)
                {
                    return exact;
                }
            }

            string lower = (rawClass ?? string.Empty).ToLowerInvariant();
            string[] pool;
            if (lower.Contains("imp_") || lower.Contains("tie"))
            {
                pool = new[] { "imp_fly_tiefighter", "imp_fly_tieinterceptor", "imp_fly_tiebomber", "imp_fly_trooptrans" };
            }
            else if (lower.Contains("all_") || lower.Contains("xwing") || lower.Contains("ywing") || lower.Contains("awing"))
            {
                pool = new[] { "all_fly_xwing", "all_fly_awing", "all_fly_ywing", "all_fly_snowspeeder" };
            }
            else if (lower.Contains("cis_") || lower.Contains("droid"))
            {
                pool = new[] { "cis_fly_droidfighter", "cis_fly_tridroidfighter", "cis_fly_greviousfighter", "cis_fly_droidgunship" };
            }
            else if (lower.Contains("rep_") || era == SwbfEra.CloneWars)
            {
                pool = new[] { "rep_fly_anakinstarfighter", "rep_fly_vwing", "rep_fly_arc170fighter", "rep_fly_gunship" };
            }
            else
            {
                pool = new[] { "all_fly_xwing", "all_fly_awing", "all_fly_ywing", "imp_fly_tiefighter", "imp_fly_tieinterceptor" };
            }

            for (int k = 0; k < pool.Length; k++)
            {
                VehicleDefinition pick = arsenal.FindVehicleById(pool[(index + k) % pool.Length]);
                if (pick != null) return pick;
            }
            return arsenal.FindVehicleById("all_fly_xwing") ?? arsenal.FindVehicleById("all_fly_snowspeeder") ?? arsenal.Vehicles[0];
        }

        /// <summary>
        /// Spawns the next iconic vehicle in front of the player on demand (triggered from VR Menu).
        /// </summary>
        public VRVehicleController SpawnNextVehicleInFrontOfPlayer()
        {
            ResolveRefs();
            WeaponArsenalLoader arsenal = BlasterSystem != null ? BlasterSystem.Arsenal : null;
            if (arsenal == null || arsenal.Vehicles.Count == 0 || PlayerRig == null) return null;

            if (PlayerRig.IsInVehicle && PlayerRig.ActiveVehicle != null)
            {
                PlayerRig.ActiveVehicle.ExitVehicle();
            }

            if (_vehiclesRoot == null)
            {
                _vehiclesRoot = new GameObject("SWBF2_Vehicles");
            }

            VehicleDefinition def = arsenal.Vehicles[_menuSpawnCycleIndex % arsenal.Vehicles.Count];
            _menuSpawnCycleIndex = (_menuSpawnCycleIndex + 1) % arsenal.Vehicles.Count;

            Camera cam = PlayerRig.PlayerCamera != null ? PlayerRig.PlayerCamera : Camera.main;
            Vector3 fwd = cam != null ? Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up) : PlayerRig.transform.forward;
            if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
            fwd.Normalize();

            float dist = def.Archetype == VehicleArchetype.SpeederBike ? 6.0f : 9.5f;
            Vector3 targetPos = PlayerRig.transform.position + fwd * dist;
            if (TryFindGround(targetPos, out Vector3 grounded))
            {
                targetPos = grounded;
            }
            else
            {
                targetPos.y = PlayerRig.transform.position.y;
            }

            // Cap total spawned vehicles to keep Quest 3 smooth
            if (_vehicles.Count >= 10)
            {
                for (int i = 0; i < _vehicles.Count; i++)
                {
                    if (_vehicles[i] != null && !_vehicles[i].IsOccupied)
                    {
                        Destroy(_vehicles[i].gameObject);
                        _vehicles.RemoveAt(i);
                        break;
                    }
                }
            }

            Quaternion spawnRot = Quaternion.LookRotation(fwd, Vector3.up);
            VRVehicleController spawned = SpawnVehicle(def, targetPos, spawnRot);
            Debug.Log($"[SWBF2VR] Spawned on-demand vehicle: {def.DisplayName}");
            return spawned;
        }

        public VRVehicleController SpawnGalleryVehicle(VehicleDefinition def, Vector3 pos, Quaternion rot, bool isSpaceFlight = false)
        {
            ResolveRefs();
            if (_vehiclesRoot == null)
            {
                _vehiclesRoot = new GameObject("SWBF2_Vehicles");
            }
            bool prevSpace = _isSpaceMap;
            _isSpaceMap = isSpaceFlight;
            VRVehicleController ctrl = SpawnVehicle(def, pos, rot);
            _isSpaceMap = prevSpace;
            return ctrl;
        }

        public void ClearVehicles()
        {
            // Cleanly eject player before destroying any vehicle GameObjects
            if (PlayerRig != null && PlayerRig.IsInVehicle && PlayerRig.ActiveVehicle != null)
            {
                PlayerRig.ActiveVehicle.ExitVehicle(forceImmediate: true);
            }

            _vehicles.Clear();
            if (_vehiclesRoot != null)
            {
                Destroy(_vehiclesRoot);
                _vehiclesRoot = null;
            }
        }

        private void Update()
        {
            if (_vehicles.Count == 0) return;
            ResolveRefs();
            if (PlayerRig == null || PlayerRig.IsInVehicle) return;
            if (MenuUI != null && MenuUI.IsOpen) return;

            bool boardTriggered = false;
            if (XRSettings.isDeviceActive)
            {
                var left = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
                if (left.isValid)
                {
                    bool gripNow = left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.grip, out float lg) && lg > 0.72f;
                    if (gripNow && !_prevLeftGrip) boardTriggered = true;
                    _prevLeftGrip = gripNow;
                }
            }
            else if (Keyboard.current != null && Keyboard.current.fKey.wasPressedThisFrame)
            {
                boardTriggered = true;
            }

            if (!boardTriggered) return;

            VRVehicleController nearest = FindNearestBoardableVehicle(PlayerRig.transform.position, BoardRangeMeters);
            if (nearest != null)
            {
                nearest.EnterVehicle(PlayerRig);
            }
        }

        private VRVehicleController FindNearestBoardableVehicle(Vector3 playerPos, float maxRange)
        {
            VRVehicleController best = null;
            float bestDist = maxRange;
            for (int i = 0; i < _vehicles.Count; i++)
            {
                VRVehicleController v = _vehicles[i];
                if (v == null || !v.IsAlive || v.IsOccupied) continue;
                float d = v.DistanceToBoard(playerPos);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = v;
                }
            }
            return best;
        }

        private void EnsureStarterVehiclesNearPlayer(WeaponArsenalLoader arsenal, SwbfEra era)
        {
            if (PlayerRig == null) return;
            Vector3 origin = PlayerRig.transform.position;

            // Skip if a map vehicle pad already spawned a vehicle right near the player
            for (int i = 0; i < _vehicles.Count; i++)
            {
                if (_vehicles[i] != null && Vector3.SqrMagnitude(_vehicles[i].transform.position - origin) < 28f * 28f)
                {
                    return;
                }
            }

            // Pick 2 era-iconic vehicles: a nimble Speeder Bike/STAP + a heavy Hovertank/Walker/Snowspeeder
            VehicleDefinition lightDef = era == SwbfEra.CloneWars
                ? (arsenal.FindVehicleById("rep_walk_oneman_atst") ?? arsenal.FindVehicleById("cis_hover_stap") ?? arsenal.FindVehicleById("imp_hover_speederbike"))
                : (arsenal.FindVehicleById("imp_hover_speederbike") ?? arsenal.FindVehicleById("cis_hover_stap"));

            VehicleDefinition heavyDef = era == SwbfEra.CloneWars
                ? (arsenal.FindVehicleById("rep_hover_fightertank") ?? arsenal.FindVehicleById("cis_hover_aat"))
                : (arsenal.FindVehicleById("all_fly_snowspeeder") ?? arsenal.FindVehicleById("imp_walk_atst") ?? arsenal.FindVehicleById("all_hover_combatspeeder"));

            Vector3 fwd = PlayerRig.transform.forward;
            Vector3 right = PlayerRig.transform.right;

            if (lightDef != null && TryFindOpenGroundNear(origin, fwd * 9f + right * 4f, minClearanceHeight: 3.5f, out Vector3 lightPos))
            {
                SpawnVehicle(lightDef, lightPos, PlayerRig.transform.rotation);
            }

            if (heavyDef != null && TryFindOpenGroundNear(origin, fwd * 13f - right * 6f, minClearanceHeight: 6.5f, out Vector3 heavyPos))
            {
                SpawnVehicle(heavyDef, heavyPos, PlayerRig.transform.rotation);
            }
        }

        private VRVehicleController SpawnVehicle(VehicleDefinition def, Vector3 pos, Quaternion rot)
        {
            var go = new GameObject($"Vehicle_{def.Id}_{_vehicles.Count + 1}");
            go.transform.SetParent(_vehiclesRoot.transform, false);
            var ctrl = go.AddComponent<VRVehicleController>();
            ctrl.Initialize(def, pos, rot, this, BoltPool, Conquest, MenuUI, _isSpaceMap);
            _vehicles.Add(ctrl);
            return ctrl;
        }

        private static string PickClassNameForEra(VehicleSpawnInfo pad, SwbfEra era)
        {
            if (era == SwbfEra.CloneWars)
            {
                if (!string.IsNullOrEmpty(pad.ClassRepATK)) return pad.ClassRepATK;
                if (!string.IsNullOrEmpty(pad.ClassRepDEF)) return pad.ClassRepDEF;
                if (!string.IsNullOrEmpty(pad.ClassCISATK)) return pad.ClassCISATK;
                if (!string.IsNullOrEmpty(pad.ClassCISDEF)) return pad.ClassCISDEF;
            }
            else
            {
                if (!string.IsNullOrEmpty(pad.ClassAllATK)) return pad.ClassAllATK;
                if (!string.IsNullOrEmpty(pad.ClassAllDEF)) return pad.ClassAllDEF;
                if (!string.IsNullOrEmpty(pad.ClassImpATK)) return pad.ClassImpATK;
                if (!string.IsNullOrEmpty(pad.ClassImpDEF)) return pad.ClassImpDEF;
            }

            // Fallback to whichever property is populated on this map pad
            if (!string.IsNullOrEmpty(pad.ClassImpATK)) return pad.ClassImpATK;
            if (!string.IsNullOrEmpty(pad.ClassAllATK)) return pad.ClassAllATK;
            if (!string.IsNullOrEmpty(pad.ClassRepATK)) return pad.ClassRepATK;
            if (!string.IsNullOrEmpty(pad.ClassCISATK)) return pad.ClassCISATK;
            return pad.ClassHisATK;
        }

        private bool TryFindOpenGroundNear(Vector3 origin, Vector3 preferredOffset, float minClearanceHeight, out Vector3 result)
        {
            Vector3[] candidates =
            {
                origin + preferredOffset,
                origin + new Vector3(-preferredOffset.x, 0f, preferredOffset.z),
                origin + new Vector3(preferredOffset.z, 0f, -preferredOffset.x),
                origin + new Vector3(-preferredOffset.z, 0f, preferredOffset.x),
                origin + preferredOffset * 1.6f
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                if (!TryFindGround(candidates[i], out Vector3 grounded)) continue;
                // Ensure the spot is not way higher/lower than player (e.g. rooftop or pit)
                if (Mathf.Abs(grounded.y - origin.y) > 4.5f) continue;
                // Check overhead clearance so we don't spawn a tall walker inside a low corridor
                if (Physics.Raycast(grounded + Vector3.up * 0.6f, Vector3.up, minClearanceHeight, ~0, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }
                result = grounded;
                return true;
            }

            result = Vector3.zero;
            return false;
        }

        private static bool TryFindGround(Vector3 pos, out Vector3 groundedPos)
        {
            if (Physics.Raycast(pos + Vector3.up * 12f, Vector3.down, out RaycastHit hit, 50f, ~0, QueryTriggerInteraction.Ignore)
                && hit.normal.y > 0.55f)
            {
                groundedPos = hit.point;
                return true;
            }
            groundedPos = pos;
            return false;
        }

        private void ResolveRefs()
        {
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (BoltPool == null) BoltPool = FindFirstObjectByType<BlasterBoltPool>();
            if (BlasterSystem == null) BlasterSystem = FindFirstObjectByType<VRBlasterSystem>();
            if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();
            if (MenuUI == null) MenuUI = FindFirstObjectByType<VRMenuUI>();
        }
    }
}
