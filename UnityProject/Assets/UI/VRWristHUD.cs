using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using SWBF2VR.Conquest;
using SWBF2VR.Core;
using SWBF2VR.Vehicles;

namespace SWBF2VR.UI
{
    public enum HudPlacementMode
    {
        Visor = 0,
        Wrist = 1,
        Off = 2
    }

    /// <summary>
    /// Classic SWBF2-style holographic Tactical Radar + Battlefront Status HUD for VR and Desktop.
    /// Supports Helmet Visor (top-left of view with gentle follow-lag), Left-Wrist diegetic dock, or Off.
    /// Displays live rotating circular radar (Command Posts, friendly/enemy squads, nearby vehicles, sweep & compass),
    /// reinforcement tickets, health/vehicle hull, weapon ammo / Force energy, capture progress, kills, and FPS.
    /// </summary>
    public class VRWristHUD : MonoBehaviour
    {
        public VRPlayerRig PlayerRig;
        public ConquestManager Conquest;

        public HudPlacementMode PlacementMode { get; private set; } = HudPlacementMode.Visor;
        public string ModeDisplayLabel => PlacementMode switch
        {
            HudPlacementMode.Wrist => "HUD: Wrist",
            HudPlacementMode.Off => "HUD: Off",
            _ => "HUD: Visor"
        };

        private const string HudModePrefKey = "BF2XR_HudMode";
        private const int RadarSize = 160;
        private const int RadarHalf = RadarSize / 2;
        private const int RadarOuterRadius = 76;
        private const float RadarUpdateInterval = 1f / 30f;

        private GameObject _hudRoot;
        private Canvas _canvas;
        private Image _panelBg;

        // Circular Tactical Radar
        private RawImage _radarImage;
        private Texture2D _radarTex;
        private Color32[] _radarBasePixels;
        private Color32[] _radarPixels;
        private Text _radarRangeText;
        private Text _radarCompassText;
        private float _radarTimer;

        // Status panel readouts
        private Image _ticketTeam1Fill;
        private Text _ticketsText;
        private Image _healthFill;
        private Text _healthText;
        private Image _subBarFill;
        private Text _subBarText;
        private Text _statsText;
        private GameObject _captureRow;
        private Text _captureText;
        private Image _captureBarFill;
        private Text _statusBanner;

        // Smooth helmet visor tracking state (tracked in player-rig local space so high vehicle speed causes zero lag/jitter)
        private Quaternion _visorLocalRot = Quaternion.identity;
        private bool _visorInitialized;

        // Cached references
        private VRBlasterSystem _blaster;
        private VehicleManager _vehicles;
        private SpaceBattleManager _spaceBattle;
        private VRMenuUI _menuUI;
        private QuestPerformanceOptimizer _perfOptimizer;
        private Font _font;

        private static readonly Color32 ColTransparent = new Color32(0, 0, 0, 0);
        private static readonly Color32 ColFriendly = new Color32(55, 175, 255, 255);
        private static readonly Color32 ColEnemy = new Color32(255, 65, 55, 255);
        private static readonly Color32 ColNeutral = new Color32(210, 220, 230, 255);
        private static readonly Color32 ColContested = new Color32(255, 220, 50, 255);
        private static readonly Color32 ColVehicle = new Color32(90, 245, 215, 240);
        private static readonly Color32 ColWhite = new Color32(255, 255, 255, 255);
        private static readonly Color32 ColNorth = new Color32(130, 235, 255, 255);

        private void Start()
        {
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();

            int savedMode = PlayerPrefs.GetInt(HudModePrefKey, (int)HudPlacementMode.Visor);
            PlacementMode = (HudPlacementMode)Mathf.Clamp(savedMode, 0, 2);

            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_font == null) _font = Resources.GetBuiltinResource<Font>("Arial.ttf");

            BuildRadarTexture();
            BuildHud();
        }

        public void CyclePlacementMode()
        {
            PlacementMode = PlacementMode switch
            {
                HudPlacementMode.Visor => HudPlacementMode.Wrist,
                HudPlacementMode.Wrist => HudPlacementMode.Off,
                _ => HudPlacementMode.Visor
            };
            PlayerPrefs.SetInt(HudModePrefKey, (int)PlacementMode);
            PlayerPrefs.Save();
            _visorInitialized = false;
            Debug.Log($"[SWBF2VR] HUD mode -> {PlacementMode}");
        }

        private void LateUpdate()
        {
            if (_hudRoot == null) return;
            ResolveRefs();

            bool hide = PlacementMode == HudPlacementMode.Off || (_menuUI != null && _menuUI.IsOpen);
            if (_hudRoot.activeSelf == hide)
            {
                _hudRoot.SetActive(!hide);
            }
            if (hide) return;

            UpdatePlacement(Time.deltaTime);
            UpdateStatusReadouts();

            _radarTimer -= Time.deltaTime;
            if (_radarTimer <= 0f)
            {
                _radarTimer = RadarUpdateInterval;
                UpdateRadarTexture();
            }
        }

        private void ResolveRefs()
        {
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();
            if (_blaster == null) _blaster = FindFirstObjectByType<VRBlasterSystem>();
            if (_vehicles == null) _vehicles = FindFirstObjectByType<VehicleManager>();
            if (_spaceBattle == null) _spaceBattle = FindFirstObjectByType<SpaceBattleManager>();
            if (_menuUI == null) _menuUI = FindFirstObjectByType<VRMenuUI>();
            if (_perfOptimizer == null) _perfOptimizer = FindFirstObjectByType<QuestPerformanceOptimizer>();
        }

        private void UpdatePlacement(float dt)
        {
            bool xr = IsXrRunning();

            if (PlacementMode == HudPlacementMode.Wrist && xr && PlayerRig != null && PlayerRig.LeftHand != null)
            {
                if (_hudRoot.transform.parent != PlayerRig.LeftHand)
                {
                    _hudRoot.transform.SetParent(PlayerRig.LeftHand, false);
                    _hudRoot.transform.localPosition = new Vector3(0.05f, 0.065f, -0.045f);
                    _hudRoot.transform.localRotation = Quaternion.Euler(35f, 18f, 0f);
                    _hudRoot.transform.localScale = Vector3.one * 0.00034f;
                }
                _visorInitialized = false;
                return;
            }

            // Helmet Visor mode (upper-left of HMD view with silky follow-lag in VR; crisp top-left dock on Desktop)
            Camera cam = PlayerRig != null && PlayerRig.PlayerCamera != null ? PlayerRig.PlayerCamera : Camera.main;
            if (cam == null) return;

            if (_hudRoot.transform.parent != transform)
            {
                _hudRoot.transform.SetParent(transform, true);
            }

            if (xr)
            {
                // Positioned in upper-right sweet spot of VR lenses at 1.25m depth for comfortable stereo convergence.
                // Smooth ONLY head-look rotation in player-rig local space, anchored directly to cam.transform.position,
                // so high-speed Speeder Bikes and Starfighters produce zero positional lag or snapping.
                Transform rigTf = PlayerRig != null ? PlayerRig.transform : cam.transform;
                Quaternion headLocalRot = Quaternion.Inverse(rigTf.rotation) * cam.transform.rotation;

                if (!_visorInitialized)
                {
                    _visorLocalRot = headLocalRot;
                    _visorInitialized = true;
                }
                else
                {
                    float follow = 1f - Mathf.Exp(-14f * Mathf.Min(dt, 0.05f));
                    _visorLocalRot = Quaternion.Slerp(_visorLocalRot, headLocalRot, follow);
                }

                Quaternion worldVisorRot = rigTf.rotation * _visorLocalRot;
                Vector3 localOffset = new Vector3(0.35f, 0.21f, 1.25f);
                Vector3 worldPos = cam.transform.position + worldVisorRot * localOffset;
                Quaternion worldRot = worldVisorRot * Quaternion.Euler(-6f, 14f, 0f);

                _hudRoot.transform.SetPositionAndRotation(worldPos, worldRot);
                _hudRoot.transform.localScale = Vector3.one * 0.00068f;
            }
            else
            {
                Vector3 targetPos = cam.transform.TransformPoint(new Vector3(0.34f, 0.20f, 0.78f));
                Quaternion targetRot = cam.transform.rotation * Quaternion.Euler(-4f, 10f, 0f);
                _hudRoot.transform.SetPositionAndRotation(targetPos, targetRot);
                _hudRoot.transform.localScale = Vector3.one * 0.00046f;
            }
        }

        private void UpdateStatusReadouts()
        {
            if (Conquest == null) return;

            // Damage flash tint on status panel
            if (_panelBg != null)
            {
                float hitA = Conquest.PlayerHitFlashAlpha;
                _panelBg.color = Color.Lerp(new Color(0.03f, 0.07f, 0.14f, 0.80f), new Color(0.65f, 0.08f, 0.08f, 0.94f), hitA);
            }

            // Reinforcement ticket bar (Team 1 Blue vs Team 2 Red)
            int t1 = Conquest.Team1Tickets;
            int t2 = Conquest.Team2Tickets;
            float t1Frac = (t1 + t2) > 0 ? (float)t1 / (t1 + t2) : 0.5f;
            if (_ticketTeam1Fill != null)
            {
                _ticketTeam1Fill.rectTransform.localScale = new Vector3(Mathf.Clamp01(t1Frac), 1f, 1f);
            }
            if (_ticketsText != null)
            {
                _ticketsText.text = $"{Conquest.Team1ShortName} {t1}   |   {t2} {Conquest.Team2ShortName}";
            }

            // Health bar (or Vehicle Hull integrity when piloting)
            bool inVehicle = PlayerRig != null && PlayerRig.IsInVehicle && PlayerRig.ActiveVehicle != null;
            float hpFrac;
            string hpLabel;
            if (inVehicle)
            {
                VRVehicleController veh = PlayerRig.ActiveVehicle;
                hpFrac = Mathf.Clamp01(veh.CurrentHealth / Mathf.Max(1f, veh.MaxHealth));
                hpLabel = $"HULL {Mathf.RoundToInt(hpFrac * 100f)}%";
            }
            else
            {
                hpFrac = Mathf.Clamp01(Conquest.PlayerHealth / Mathf.Max(1f, Conquest.MaxPlayerHealth));
                hpLabel = $"HP {Mathf.CeilToInt(Conquest.PlayerHealth)}";
            }

            if (_healthFill != null)
            {
                _healthFill.rectTransform.localScale = new Vector3(hpFrac, 1f, 1f);
                _healthFill.color = hpFrac > 0.55f
                    ? new Color(0.20f, 0.90f, 0.45f)
                    : (hpFrac > 0.28f ? new Color(1f, 0.78f, 0.15f) : new Color(1f, 0.22f, 0.18f));
            }
            if (_healthText != null) _healthText.text = hpLabel;

            // Secondary bar: Vehicle Speed / Jedi Force Energy / Blaster Ammo
            if (_subBarFill != null && _subBarText != null)
            {
                VRLightsaber saber = VRLightsaber.ActiveInstance;
                if (inVehicle)
                {
                    VRVehicleController veh = PlayerRig.ActiveVehicle;
                    float spdFrac = Mathf.Clamp01(veh.CurrentSpeed / Mathf.Max(1f, veh.Definition != null ? veh.Definition.BoostSpeed : 40f));
                    _subBarFill.rectTransform.localScale = new Vector3(Mathf.Max(0.03f, spdFrac), 1f, 1f);
                    _subBarFill.color = new Color(0.28f, 0.88f, 1.0f);
                    _subBarText.text = $"{(veh.Definition != null ? veh.Definition.DisplayName : "VEHICLE")} • {Mathf.RoundToInt(veh.CurrentSpeed * 3.6f)} KM/H";
                }
                else if (saber != null && saber.IsEquipped)
                {
                    _subBarFill.rectTransform.localScale = new Vector3(Mathf.Clamp01(saber.ForceFraction), 1f, 1f);
                    _subBarFill.color = new Color(0.24f, 0.72f, 1.0f);
                    _subBarText.text = $"FORCE {Mathf.FloorToInt(saber.ForceEnergy)}";
                }
                else if (_blaster != null)
                {
                    _subBarFill.rectTransform.localScale = new Vector3(1f, 1f, 1f);
                    _subBarFill.color = new Color(0.22f, 0.62f, 0.88f);
                    _subBarText.text = $"{_blaster.ActiveWeaponName}  [{_blaster.CurrentAmmo}]";
                }
            }

            // Stats line (CPs, Kills, FPS)
            if (_statsText != null)
            {
                string fpsTag = _perfOptimizer != null ? $" • {_perfOptimizer.CurrentFps} FPS" : "";
                _statsText.text = $"CP {Conquest.Team1CommandPosts}/{Conquest.TotalCommandPosts} • KILLS {Conquest.PlayerKills}{fpsTag}";
            }

            // Capture progress row
            CommandPostZone cp = Conquest.PlayerActiveCP;
            bool showCap = cp != null;
            if (_captureRow != null) _captureRow.SetActive(showCap);
            if (showCap)
            {
                float normalized = (cp.ControlValue + 1f) * 0.5f;
                if (_captureBarFill != null)
                {
                    _captureBarFill.rectTransform.localScale = new Vector3(Mathf.Clamp01(normalized), 1f, 1f);
                    _captureBarFill.color = cp.IsContested
                        ? Color.yellow
                        : (cp.ControlValue >= 0f ? new Color(0.22f, 0.68f, 1f) : new Color(1f, 0.25f, 0.2f));
                }
                if (_captureText != null)
                {
                    _captureText.text = cp.IsContested ? $"CONTESTED: {cp.PostName}" : $"CAPTURING: {cp.PostName}";
                }
            }

            // Match end banner
            if (_statusBanner != null)
            {
                bool hasStatus = !string.IsNullOrEmpty(Conquest.MatchStatus);
                _statusBanner.gameObject.SetActive(hasStatus);
                if (hasStatus)
                {
                    _statusBanner.text = Conquest.MatchStatus;
                    _statusBanner.color = Conquest.MatchStatus.StartsWith("V")
                        ? new Color(0.30f, 0.90f, 1.0f)
                        : new Color(1.0f, 0.30f, 0.25f);
                }
            }
        }

        private void UpdateRadarTexture()
        {
            if (_radarTex == null || _radarBasePixels == null || _radarPixels == null) return;

            Array.Copy(_radarBasePixels, _radarPixels, _radarBasePixels.Length);

            Transform refTf = PlayerRig != null && PlayerRig.PlayerCamera != null
                ? PlayerRig.PlayerCamera.transform
                : (PlayerRig != null ? PlayerRig.transform : transform);

            Vector3 origin = refTf.position;
            Vector3 flatFwd = Vector3.ProjectOnPlane(refTf.forward, Vector3.up);
            if (flatFwd.sqrMagnitude < 0.001f) flatFwd = Vector3.forward;
            flatFwd.Normalize();
            float yawDeg = Mathf.Atan2(flatFwd.x, flatFwd.z) * Mathf.Rad2Deg;
            float yawRad = yawDeg * Mathf.Deg2Rad;
            float cosY = Mathf.Cos(yawRad);
            float sinY = Mathf.Sin(yawRad);

            // Auto-scale radar range: 85m on foot, 150m in ground vehicle, 260m planetary fighter, 2200m space battle
            float radarRange = 85f;
            string rangeLabel = "85M";
            if (Conquest != null && Conquest.IsSpaceBattle)
            {
                radarRange = 2200f;
                rangeLabel = "2.2KM";
            }
            else if (PlayerRig != null && PlayerRig.IsInVehicle && PlayerRig.ActiveVehicle != null && PlayerRig.ActiveVehicle.Definition != null)
            {
                if (PlayerRig.ActiveVehicle.Definition.Archetype == SWBF2VR.Loader.VehicleArchetype.Starfighter)
                {
                    radarRange = 260f;
                    rangeLabel = "260M";
                }
                else
                {
                    radarRange = 150f;
                    rangeLabel = "150M";
                }
            }

            if (_radarRangeText != null) _radarRangeText.text = rangeLabel;
            if (_radarCompassText != null) _radarCompassText.text = GetCompassLabel(yawDeg);

            float pixelsPerMeter = (RadarOuterRadius - 5f) / radarRange;

            // 1. Subtle rotating tactical sweep line
            float sweepAngle = (Time.time * 1.45f) % (Mathf.PI * 2f);
            DrawRadarLine(RadarHalf, RadarHalf,
                RadarHalf + Mathf.RoundToInt(Mathf.Sin(sweepAngle) * (RadarOuterRadius - 2)),
                RadarHalf + Mathf.RoundToInt(Mathf.Cos(sweepAngle) * (RadarOuterRadius - 2)),
                new Color32(65, 220, 255, 85));

            // 2. Rotating North indicator pip on the rim
            float northRx = -sinY;
            float northRz = cosY;
            int nx = RadarHalf + Mathf.RoundToInt(northRx * (RadarOuterRadius - 2));
            int ny = RadarHalf + Mathf.RoundToInt(northRz * (RadarOuterRadius - 2));
            DrawDisc(nx, ny, 3, ColNorth);

            // 3. Vehicles (cyan diamonds within radar range)
            if (_vehicles != null)
            {
                IReadOnlyList<VRVehicleController> vehs = _vehicles.ActiveVehicles;
                for (int i = 0; i < vehs.Count; i++)
                {
                    VRVehicleController v = vehs[i];
                    if (v == null || !v.IsAlive || v.IsOccupied) continue;
                    if (TryProjectToRadar(v.transform.position, origin, cosY, sinY, pixelsPerMeter, clampToRim: false, out int px, out int py))
                    {
                        DrawDiamond(px, py, 3, ColVehicle);
                    }
                }
            }

            // 4. Friendly & Enemy Soldiers (dots within radar range)
            if (Conquest != null)
            {
                IReadOnlyList<SoldierBot> allies = Conquest.Team1Bots;
                for (int i = 0; i < allies.Count; i++)
                {
                    SoldierBot b = allies[i];
                    if (b == null || !b.IsAlive) continue;
                    if (TryProjectToRadar(b.transform.position, origin, cosY, sinY, pixelsPerMeter, clampToRim: false, out int px, out int py))
                    {
                        DrawDisc(px, py, 2, ColFriendly);
                    }
                }

                IReadOnlyList<SoldierBot> enemies = Conquest.Team2Bots;
                for (int i = 0; i < enemies.Count; i++)
                {
                    SoldierBot b = enemies[i];
                    if (b == null || !b.IsAlive) continue;
                    if (TryProjectToRadar(b.transform.position, origin, cosY, sinY, pixelsPerMeter, clampToRim: false, out int px, out int py))
                    {
                        DrawDisc(px, py, 2, ColEnemy);
                    }
                }

                // 5. Command Posts (bold ringed circles, clamped to rim when beyond range so you always know CP bearings)
                IReadOnlyList<CommandPostZone> cps = Conquest.CommandPosts;
                bool pulse = (Mathf.Sin(Time.time * 7f) > 0f);
                for (int i = 0; i < cps.Count; i++)
                {
                    CommandPostZone cp = cps[i];
                    if (cp == null) continue;
                    if (TryProjectToRadar(cp.transform.position, origin, cosY, sinY, pixelsPerMeter, clampToRim: true, out int px, out int py))
                    {
                        Color32 fill = cp.IsContested && pulse
                            ? ColContested
                            : (cp.OwnerTeam == 1 ? ColFriendly : (cp.OwnerTeam == 2 ? ColEnemy : ColNeutral));
                        DrawDisc(px, py, 5, ColWhite);
                        DrawDisc(px, py, 4, fill);
                    }
                }
            }

            // 5b. Space Battle AI Starfighters & Enemy Capital Ship Subsystems
            if (_spaceBattle != null && _spaceBattle.IsSpaceBattleActive)
            {
                IReadOnlyList<AIStarfighter> f1 = _spaceBattle.Team1Fighters;
                for (int i = 0; i < f1.Count; i++)
                {
                    AIStarfighter f = f1[i];
                    if (f == null || !f.IsAlive) continue;
                    if (TryProjectToRadar(f.transform.position, origin, cosY, sinY, pixelsPerMeter, clampToRim: false, out int px, out int py))
                    {
                        DrawDisc(px, py, 2, ColFriendly);
                    }
                }

                IReadOnlyList<AIStarfighter> f2 = _spaceBattle.Team2Fighters;
                for (int i = 0; i < f2.Count; i++)
                {
                    AIStarfighter f = f2[i];
                    if (f == null || !f.IsAlive) continue;
                    if (TryProjectToRadar(f.transform.position, origin, cosY, sinY, pixelsPerMeter, clampToRim: true, out int px, out int py))
                    {
                        DrawDisc(px, py, 2, ColEnemy);
                    }
                }

                IReadOnlyList<SpaceSubsystemTarget> subs = _spaceBattle.Subsystems;
                for (int i = 0; i < subs.Count; i++)
                {
                    SpaceSubsystemTarget s = subs[i];
                    if (s == null || s.IsDestroyed || s.Team != 2 || s.IsTurret) continue;
                    if (TryProjectToRadar(s.transform.position, origin, cosY, sinY, pixelsPerMeter, clampToRim: true, out int px, out int py))
                    {
                        DrawDiamond(px, py, 5, ColWhite);
                        DrawDiamond(px, py, 4, ColContested);
                    }
                }
            }

            // 6. Center Player Chevron (always pointing straight up)
            DrawPlayerChevron(RadarHalf, RadarHalf);

            _radarTex.SetPixels32(_radarPixels);
            _radarTex.Apply(false);
        }

        private static bool TryProjectToRadar(
            Vector3 targetWorld,
            Vector3 originWorld,
            float cosY,
            float sinY,
            float pixelsPerMeter,
            bool clampToRim,
            out int px,
            out int py)
        {
            float wx = targetWorld.x - originWorld.x;
            float wz = targetWorld.z - originWorld.z;

            // Rotate into player-heading space (+Z up on radar, +X right on radar)
            float rx = wx * cosY - wz * sinY;
            float rz = wx * sinY + wz * cosY;

            float fx = rx * pixelsPerMeter;
            float fy = rz * pixelsPerMeter;
            float maxR = RadarOuterRadius - 6f;
            float distSq = fx * fx + fy * fy;

            if (distSq > maxR * maxR)
            {
                if (!clampToRim)
                {
                    px = py = 0;
                    return false;
                }
                float inv = maxR / Mathf.Sqrt(distSq);
                fx *= inv;
                fy *= inv;
            }

            px = RadarHalf + Mathf.RoundToInt(fx);
            py = RadarHalf + Mathf.RoundToInt(fy);
            return true;
        }

        private void BuildRadarTexture()
        {
            _radarTex = new Texture2D(RadarSize, RadarSize, TextureFormat.RGBA32, mipChain: false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = "BF2XR_TacticalRadarTex"
            };
            _radarBasePixels = new Color32[RadarSize * RadarSize];
            _radarPixels = new Color32[RadarSize * RadarSize];

            float maxR = RadarOuterRadius;
            for (int y = 0; y < RadarSize; y++)
            {
                int dy = y - RadarHalf;
                for (int x = 0; x < RadarSize; x++)
                {
                    int dx = x - RadarHalf;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    int idx = y * RadarSize + x;

                    if (r > maxR + 1.5f)
                    {
                        _radarBasePixels[idx] = ColTransparent;
                        continue;
                    }

                    // Outer luminous cyan bezel
                    if (r >= maxR - 2.2f)
                    {
                        float edgeA = Mathf.Clamp01(1f - Mathf.Abs(r - (maxR - 0.8f)) / 2.0f);
                        _radarBasePixels[idx] = new Color32(75, 220, 255, (byte)(edgeA * 235));
                        continue;
                    }

                    // Dark translucent Star Wars holographic disc background
                    byte bgR = 8, bgG = 22, bgB = 42, bgA = 195;

                    // Forward 54-degree FOV cone (pointing upward: dy > 0 && |dx| <= dy * tan(27°))
                    if (dy > 2 && Mathf.Abs(dx) <= dy * 0.52f)
                    {
                        bgR += 10;
                        bgG += 32;
                        bgB += 48;
                        bgA = 212;
                    }

                    // Concentric range rings & faint crosshairs
                    bool onRing = Mathf.Abs(r - maxR * 0.50f) < 0.75f || Mathf.Abs(r - maxR * 0.78f) < 0.65f;
                    bool onAxis = (dx == 0 || dy == 0) && r > 8f;
                    if (onRing || onAxis)
                    {
                        bgR = (byte)Mathf.Min(255, bgR + 28);
                        bgG = (byte)Mathf.Min(255, bgG + 75);
                        bgB = (byte)Mathf.Min(255, bgB + 95);
                        bgA = 220;
                    }

                    _radarBasePixels[idx] = new Color32(bgR, bgG, bgB, bgA);
                }
            }

            Array.Copy(_radarBasePixels, _radarPixels, _radarPixels.Length);
            _radarTex.SetPixels32(_radarPixels);
            _radarTex.Apply(false);
        }

        private void DrawDisc(int cx, int cy, int radius, Color32 col)
        {
            int r2 = radius * radius;
            for (int dy = -radius; dy <= radius; dy++)
            {
                int y = cy + dy;
                if (y < 0 || y >= RadarSize) continue;
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (dx * dx + dy * dy > r2) continue;
                    int x = cx + dx;
                    if (x < 0 || x >= RadarSize) continue;
                    _radarPixels[y * RadarSize + x] = col;
                }
            }
        }

        private void DrawDiamond(int cx, int cy, int radius, Color32 col)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                int y = cy + dy;
                if (y < 0 || y >= RadarSize) continue;
                int span = radius - Mathf.Abs(dy);
                for (int dx = -span; dx <= span; dx++)
                {
                    int x = cx + dx;
                    if (x < 0 || x >= RadarSize) continue;
                    _radarPixels[y * RadarSize + x] = col;
                }
            }
        }

        private void DrawPlayerChevron(int cx, int cy)
        {
            // Crisp upward-pointing white/cyan triangle at center
            for (int dy = -3; dy <= 5; dy++)
            {
                int y = cy + dy;
                if (y < 0 || y >= RadarSize) continue;
                int halfW = dy >= 0 ? Mathf.Max(0, (5 - dy) * 3 / 4) : 3;
                for (int dx = -halfW; dx <= halfW; dx++)
                {
                    // Cut tiny notch at bottom center for classic chevron silhouette
                    if (dy < -1 && Mathf.Abs(dx) <= 1) continue;
                    int x = cx + dx;
                    if (x < 0 || x >= RadarSize) continue;
                    _radarPixels[y * RadarSize + x] = ColWhite;
                }
            }
        }

        private void DrawRadarLine(int x0, int y0, int x1, int y1, Color32 col)
        {
            int dx = Mathf.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Mathf.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            while (true)
            {
                if (x0 >= 0 && x0 < RadarSize && y0 >= 0 && y0 < RadarSize)
                {
                    int idx = y0 * RadarSize + x0;
                    Color32 dst = _radarPixels[idx];
                    if (dst.a > 0)
                    {
                        float a = col.a / 255f;
                        _radarPixels[idx] = new Color32(
                            (byte)Mathf.Min(255, dst.r + col.r * a),
                            (byte)Mathf.Min(255, dst.g + col.g * a),
                            (byte)Mathf.Min(255, dst.b + col.b * a),
                            dst.a);
                    }
                }
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private static string GetCompassLabel(float yawDeg)
        {
            float a = ((yawDeg % 360f) + 360f) % 360f;
            if (a < 22.5f || a >= 337.5f) return "N";
            if (a < 67.5f) return "NE";
            if (a < 112.5f) return "E";
            if (a < 157.5f) return "SE";
            if (a < 202.5f) return "S";
            if (a < 247.5f) return "SW";
            if (a < 292.5f) return "W";
            return "NW";
        }

        private void BuildHud()
        {
            _hudRoot = new GameObject("BF2XR_Tactical_HUD");
            _hudRoot.transform.SetParent(transform, false);

            _canvas = _hudRoot.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.WorldSpace;
            var rootRt = _hudRoot.GetComponent<RectTransform>();
            rootRt.sizeDelta = new Vector2(540f, 184f);

            // Right side: Circular SWBF2 Tactical Radar (176 x 176) in the classic upper-right corner
            var radarGo = new GameObject("TacticalRadar");
            radarGo.transform.SetParent(_hudRoot.transform, false);
            var radarRt = radarGo.AddComponent<RectTransform>();
            radarRt.anchoredPosition = new Vector2(178f, 0f);
            radarRt.sizeDelta = new Vector2(176f, 176f);
            _radarImage = radarGo.AddComponent<RawImage>();
            _radarImage.texture = _radarTex;
            _radarImage.color = Color.white;

            _radarCompassText = CreateText(radarGo.transform, "Compass", "N", 16, TextAnchor.MiddleCenter,
                new Vector2(0f, 70f), new Vector2(44f, 22f), new Color(0.55f, 0.95f, 1.0f));
            _radarRangeText = CreateText(radarGo.transform, "Range", "85M", 13, TextAnchor.MiddleCenter,
                new Vector2(0f, -70f), new Vector2(68f, 18f), new Color(0.65f, 0.88f, 1.0f));

            // Left of radar: Translucent Battlefront Status Card (340 x 170)
            var statusGo = new GameObject("StatusPanel");
            statusGo.transform.SetParent(_hudRoot.transform, false);
            var statusRt = statusGo.AddComponent<RectTransform>();
            statusRt.anchoredPosition = new Vector2(-92f, 0f);
            statusRt.sizeDelta = new Vector2(340f, 170f);
            _panelBg = statusGo.AddComponent<Image>();
            _panelBg.color = new Color(0.03f, 0.07f, 0.14f, 0.80f);

            // Subtle cyan top accent trim
            CreateRect(statusGo.transform, "TopTrim", new Vector2(0f, 83f), new Vector2(340f, 3f), new Color(0.28f, 0.85f, 1.0f, 0.85f));

            // 1. Reinforcement Tickets split bar (Blue vs Red)
            var ticketBg = CreateRect(statusGo.transform, "Tickets_Bg", new Vector2(0f, 58f), new Vector2(316f, 24f), new Color(0.82f, 0.18f, 0.16f, 0.92f));
            _ticketTeam1Fill = CreateRect(ticketBg.transform, "Tickets_Team1", Vector2.zero, new Vector2(316f, 24f), new Color(0.16f, 0.56f, 0.95f, 0.95f));
            _ticketTeam1Fill.rectTransform.pivot = new Vector2(0f, 0.5f);
            _ticketTeam1Fill.rectTransform.anchoredPosition = new Vector2(-158f, 0f);
            _ticketsText = CreateText(ticketBg.transform, "Tickets_Text", "REB 100   |   100 IMP", 16, TextAnchor.MiddleCenter,
                Vector2.zero, new Vector2(312f, 24f), Color.white);

            // 2. Health / Vehicle Hull Bar
            var hpBg = CreateRect(statusGo.transform, "HP_Bg", new Vector2(0f, 26f), new Vector2(316f, 22f), new Color(0.10f, 0.15f, 0.22f, 0.95f));
            _healthFill = CreateRect(hpBg.transform, "HP_Fill", Vector2.zero, new Vector2(310f, 16f), new Color(0.20f, 0.90f, 0.45f));
            _healthFill.rectTransform.pivot = new Vector2(0f, 0.5f);
            _healthFill.rectTransform.anchoredPosition = new Vector2(-155f, 0f);
            _healthText = CreateText(hpBg.transform, "HP_Text", "HP 100", 15, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(308f, 22f), Color.white);

            // 3. Weapon Ammo / Force Energy / Vehicle Speed Bar
            var subBg = CreateRect(statusGo.transform, "Sub_Bg", new Vector2(0f, -2f), new Vector2(316f, 20f), new Color(0.08f, 0.13f, 0.20f, 0.95f));
            _subBarFill = CreateRect(subBg.transform, "Sub_Fill", Vector2.zero, new Vector2(310f, 14f), new Color(0.24f, 0.72f, 1.0f));
            _subBarFill.rectTransform.pivot = new Vector2(0f, 0.5f);
            _subBarFill.rectTransform.anchoredPosition = new Vector2(-155f, 0f);
            _subBarText = CreateText(subBg.transform, "Sub_Text", "E-11 Imperial Rifle [40]", 13, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(308f, 20f), Color.white);

            // 4. Stats Row (CPs, Kills, FPS)
            _statsText = CreateText(statusGo.transform, "Stats", "CP 0/0 • KILLS 0", 15, TextAnchor.MiddleCenter,
                new Vector2(0f, -28f), new Vector2(316f, 22f), new Color(0.75f, 0.88f, 0.98f));

            // 5. Command Post Capture Progress Row
            _captureRow = new GameObject("CaptureRow");
            _captureRow.transform.SetParent(statusGo.transform, false);
            var capRt = _captureRow.AddComponent<RectTransform>();
            capRt.anchoredPosition = new Vector2(0f, -58f);
            capRt.sizeDelta = new Vector2(316f, 36f);
            _captureText = CreateText(_captureRow.transform, "CapText", "CAPTURING", 13, TextAnchor.MiddleCenter,
                new Vector2(0f, 9f), new Vector2(316f, 18f), Color.white);
            var capBg = CreateRect(_captureRow.transform, "CapBg", new Vector2(0f, -9f), new Vector2(310f, 11f), new Color(0.14f, 0.18f, 0.24f));
            _captureBarFill = CreateRect(capBg.transform, "CapFill", Vector2.zero, new Vector2(304f, 8f), Color.cyan);
            _captureBarFill.rectTransform.pivot = new Vector2(0f, 0.5f);
            _captureBarFill.rectTransform.anchoredPosition = new Vector2(-152f, 0f);
            _captureRow.SetActive(false);

            // 6. Victory / Defeat Banner
            _statusBanner = CreateText(statusGo.transform, "StatusBanner", "", 26, TextAnchor.MiddleCenter,
                new Vector2(0f, -58f), new Vector2(316f, 36f), Color.cyan);
            _statusBanner.gameObject.SetActive(false);
        }

        private Image CreateRect(Transform parent, string name, Vector2 pos, Vector2 size, Color col)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            var img = go.AddComponent<Image>();
            img.color = col;
            return img;
        }

        private Text CreateText(Transform parent, string name, string content, int size, TextAnchor align, Vector2 pos, Vector2 dims, Color col)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = dims;
            var txt = go.AddComponent<Text>();
            txt.font = _font;
            txt.text = content;
            txt.fontSize = size;
            txt.alignment = align;
            txt.color = col;
            return txt;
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
            if (_radarTex != null)
            {
                Destroy(_radarTex);
                _radarTex = null;
            }
        }
    }
}
