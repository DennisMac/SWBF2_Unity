using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;
using SWBF2VR.Conquest;
using SWBF2VR.Core;
using SWBF2VR.Vehicles;

namespace SWBF2VR.UI
{
    /// <summary>
    /// In-headset World Space VR Menu with right-hand laser pointer selection,
    /// paginated SWBF2 map selector, and VR comfort settings.
    /// Toggle with Left Menu / Y button in VR, or Tab / M on desktop.
    /// </summary>
    public class VRMenuUI : MonoBehaviour
    {
        public WorldBootstrapper Bootstrapper;
        public VRPlayerRig PlayerRig;
        public ConquestManager Conquest;

        public bool IsOpen { get; private set; }

        private const int MapsPerPage = 12;
        private static readonly Color PanelBg = new Color(0.05f, 0.08f, 0.14f, 0.92f);
        private static readonly Color BtnNormal = new Color(0.11f, 0.18f, 0.28f, 0.95f);
        private static readonly Color BtnActive = new Color(0.12f, 0.42f, 0.58f, 0.98f);
        private static readonly Color BtnHover = new Color(0.20f, 0.62f, 0.85f, 1.0f);
        private static readonly Color AccentCyan = new Color(0.35f, 0.85f, 1.0f, 1.0f);

        private static readonly Dictionary<string, string> FriendlyNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "tat/tat2.lvl", "Tatooine: Mos Eisley" },
            { "tat/tat3.lvl", "Tatooine: Jabba's Palace" },
            { "kam/kam1.lvl", "Kamino: Tipoca City" },
            { "kas/kas2.lvl", "Kashyyyk: Beachhead" },
            { "cor/cor1.lvl", "Coruscant: Jedi Temple" },
            { "dea/dea1.lvl", "Death Star: Interior" },
            { "end/end1.lvl", "Endor: Bunker" },
            { "fel/fel1.lvl", "Felucia: Marshland" },
            { "geo/geo1.lvl", "Geonosis: Dust Plains" },
            { "hot/hot1.lvl", "Hoth: Echo Base" },
            { "mus/mus1.lvl", "Mustafar: Refinery" },
            { "myg/myg1.lvl", "Mygeeto: War-Torn City" },
            { "nab/nab2.lvl", "Naboo: Theed" },
            { "pol/pol1.lvl", "Polis Massa: Medical Facility" },
            { "tan/tan1.lvl", "Tantive IV: Interior" },
            { "uta/uta1.lvl", "Utapau: Sinkhole" },
            { "yav/yav1.lvl", "Yavin 4: Temple" },
            { "dag/dag1.lvl", "Dagobah: Swamp" },
            { "BES/bes1.lvl", "Bespin: Platforms" },
            { "BES/bes2.lvl", "Bespin: Cloud City" }
        };

        private sealed class MenuButtonEntry
        {
            public GameObject Go;
            public Image Bg;
            public Text Label;
            public BoxCollider Collider;
            public Action OnClick;
            public bool IsSelected;
        }

        private GameObject _menuRoot;
        private Text _headerText;
        private Text _pageText;
        private MenuButtonEntry _turnBtn;
        private MenuButtonEntry _heightBtn;
        private MenuButtonEntry _speedBtn;
        private MenuButtonEntry _squadSizeBtn;
        private MenuButtonEntry _eraBtn;
        private MenuButtonEntry _musicBtn;
        private MenuButtonEntry _perfBtn;
        private MenuButtonEntry _wifiBtn;
        private MenuButtonEntry _spawnVehicleBtn;
        private MenuButtonEntry _hudModeBtn;
        private MenuButtonEntry _collisionBtn;
        private MenuButtonEntry _flightPitchBtn;
        private MenuButtonEntry _debugFlyBtn;
        private VRBlasterSystem _blasterSystem;
        private VRWristHUD _wristHud;
        private readonly List<MenuButtonEntry> _mapButtons = new List<MenuButtonEntry>();
        private readonly List<MenuButtonEntry> _allButtons = new List<MenuButtonEntry>();
        private MenuButtonEntry _hoveredButton;

        private LineRenderer _laser;
        private Font _font;
        private int _pageIndex;
        private bool _prevMenuTogglePressed;
        private bool _prevTriggerPressed;

        private void Start()
        {
            if (Bootstrapper == null) Bootstrapper = FindFirstObjectByType<WorldBootstrapper>();
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();

            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_font == null) _font = Resources.GetBuiltinResource<Font>("Arial.ttf");

            BuildMenuCanvas();
            BuildLaserPointer();
            SetMenuOpen(false);
        }

        private void Update()
        {
            CheckToggleInput();
            if (!IsOpen) return;

            KeepMenuReachable();
            UpdatePointerAndClicks();
        }

        /// <summary>
        /// Keeps the open VR menu within reach if the player walks away or falls (never left behind).
        /// </summary>
        private void OnDisable()
        {
            if (PlayerRig != null) PlayerRig.FreezeMovement = false;
        }

        private void KeepMenuReachable()
        {
            Camera cam = PlayerRig != null && PlayerRig.PlayerCamera != null ? PlayerRig.PlayerCamera : Camera.main;
            if (cam == null || _menuRoot == null) return;

            Vector3 delta = _menuRoot.transform.position - cam.transform.position;
            if (delta.sqrMagnitude > 2.6f * 2.6f || Mathf.Abs(delta.y) > 0.9f)
            {
                PositionMenuInFrontOfPlayer();
            }
        }

        private void CheckToggleInput()
        {
            bool togglePressed = false;

            if (Keyboard.current != null && (Keyboard.current.tabKey.wasPressedThisFrame || Keyboard.current.mKey.wasPressedThisFrame))
            {
                SetMenuOpen(!IsOpen);
                return;
            }

            var left = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
            if (left.isValid)
            {
                if (left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.menuButton, out bool menuBtn) && menuBtn)
                    togglePressed = true;
                if (left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.secondaryButton, out bool yBtn) && yBtn)
                    togglePressed = true;
            }

            if (togglePressed && !_prevMenuTogglePressed)
            {
                SetMenuOpen(!IsOpen);
            }
            _prevMenuTogglePressed = togglePressed;
        }

        public void SetMenuOpen(bool open)
        {
            IsOpen = open;
            if (_menuRoot != null) _menuRoot.SetActive(open);
            if (_laser != null) _laser.enabled = open;
            if (PlayerRig != null) PlayerRig.FreezeMovement = open;

            if (open)
            {
                PositionMenuInFrontOfPlayer();
                RefreshMenuState();
            }
        }

        private void PositionMenuInFrontOfPlayer()
        {
            Camera cam = PlayerRig != null && PlayerRig.PlayerCamera != null ? PlayerRig.PlayerCamera : Camera.main;
            if (cam == null || _menuRoot == null) return;

            Vector3 flatForward = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.001f) flatForward = Vector3.forward;
            flatForward.Normalize();

            _menuRoot.transform.position = cam.transform.position + flatForward * 1.65f + Vector3.down * 0.05f;
            _menuRoot.transform.rotation = Quaternion.LookRotation(flatForward, Vector3.up);
        }

        private void RefreshMenuState()
        {
            if (Bootstrapper == null) return;

            IReadOnlyList<string> maps = Bootstrapper.DiscoveredMaps;
            int totalPages = Mathf.Max(1, Mathf.CeilToInt(maps.Count / (float)MapsPerPage));
            _pageIndex = Mathf.Clamp(_pageIndex, 0, totalPages - 1);

            if (_headerText != null)
            {
                string current = string.IsNullOrEmpty(Bootstrapper.ActiveMapLvl) ? "None" : GetDisplayName(Bootstrapper.ActiveMapLvl);
                string matchTag = (Conquest != null && !string.IsNullOrEmpty(Conquest.MatchStatus)) ? $"  [{Conquest.MatchStatus}]" : "";
                string wifiTag = (Bootstrapper.WifiServer != null && Bootstrapper.WifiServer.IsRunning)
                    ? $"  |  Wi-Fi: {Bootstrapper.WifiServer.ServerUrl}"
                    : "";
                _headerText.text = $"BF2XR  |  {current}{matchTag}{wifiTag}";
            }
            if (_pageText != null)
            {
                _pageText.text = $"Page {_pageIndex + 1} / {totalPages}  ({maps.Count} maps)";
            }

            int startIdx = _pageIndex * MapsPerPage;
            for (int i = 0; i < _mapButtons.Count; i++)
            {
                MenuButtonEntry btn = _mapButtons[i];
                int mapIdx = startIdx + i;
                if (mapIdx < maps.Count)
                {
                    string lvlPath = maps[mapIdx];
                    btn.Go.SetActive(true);
                    btn.Label.text = GetDisplayName(lvlPath);
                    btn.IsSelected = string.Equals(lvlPath, Bootstrapper.ActiveMapLvl, StringComparison.OrdinalIgnoreCase);
                    btn.Bg.color = btn.IsSelected ? BtnActive : BtnNormal;
                    string captured = lvlPath;
                    btn.OnClick = () =>
                    {
                        Bootstrapper.LoadMap(captured);
                        SetMenuOpen(false);
                    };
                }
                else
                {
                    btn.Go.SetActive(false);
                    btn.OnClick = null;
                }
            }

            if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();
            if (_blasterSystem == null) _blasterSystem = FindFirstObjectByType<VRBlasterSystem>();
            if (_wristHud == null) _wristHud = FindFirstObjectByType<VRWristHUD>();
            if (_hudModeBtn != null && _wristHud != null)
            {
                _hudModeBtn.Label.text = _wristHud.ModeDisplayLabel;
            }
            if (Conquest != null)
            {
                if (_squadSizeBtn != null)
                    _squadSizeBtn.Label.text = $"Squads: {Conquest.BotsPerTeam}v{Conquest.BotsPerTeam}";
                if (_eraBtn != null)
                    _eraBtn.Label.text = Conquest.EraDisplayLabel;
            }
            if (_musicBtn != null && Bootstrapper != null && Bootstrapper.MusicStreamer != null)
            {
                _musicBtn.Label.text = Bootstrapper.MusicStreamer.MusicEnabled ? "Music: ON" : "Music: OFF";
            }
            if (_perfBtn != null && Bootstrapper != null && Bootstrapper.PerfOptimizer != null)
            {
                _perfBtn.Label.text = Bootstrapper.PerfOptimizer.ShadowsEnabled ? "Shadows: ON" : "Shadows: OFF";
            }
            if (_wifiBtn != null && Bootstrapper != null)
            {
                bool running = Bootstrapper.WifiServer != null && Bootstrapper.WifiServer.IsRunning;
                _wifiBtn.Label.text = running ? "Wi-Fi: ON" : "Wi-Fi Files";
                _wifiBtn.Bg.color = running ? BtnActive : BtnNormal;
            }
            if (_spawnVehicleBtn != null && Bootstrapper != null && Bootstrapper.Vehicles != null)
            {
                _spawnVehicleBtn.Label.text = $"Spawn: {Bootstrapper.Vehicles.NextMenuVehicleName}";
            }

            if (_collisionBtn != null)
            {
                CollisionDebugView collision = Bootstrapper.CollisionDebug;
                _collisionBtn.Label.text = collision != null ? collision.ModeDisplayLabel : "Coll: Visual";
                _collisionBtn.Bg.color = collision != null && collision.CurrentMode != CollisionDebugView.Mode.Visual
                    ? BtnActive
                    : BtnNormal;
            }
            if (_flightPitchBtn != null)
            {
                _flightPitchBtn.Label.text = VRVehicleController.InvertFlightPitch ? "Pitch: Invert" : "Pitch: Normal";
                _flightPitchBtn.Bg.color = VRVehicleController.InvertFlightPitch ? BtnActive : BtnNormal;
            }
            if (_debugFlyBtn != null)
            {
                bool flying = PlayerRig != null && PlayerRig.DebugFlyMode;
                _debugFlyBtn.Label.text = flying ? "Fly: On" : "Fly: Off";
                _debugFlyBtn.Bg.color = flying ? BtnActive : BtnNormal;
            }

            if (PlayerRig != null)
            {
                if (_turnBtn != null)
                    _turnBtn.Label.text = PlayerRig.UseSmoothTurn ? "Turn: Smooth" : "Turn: Snap 30°";
                if (_heightBtn != null)
                    _heightBtn.Label.text = PlayerRig.SeatedMode ? "Height: Seated" : "Height: Standing";
                if (_speedBtn != null)
                    _speedBtn.Label.text = PlayerRig.MoveSpeed > 8f ? "Speed: Fast" : "Speed: Normal";
            }
        }

        private void UpdatePointerAndClicks()
        {
            Ray ray;
            bool triggerNow = false;
            bool isXr = IsXrRunning();

            if (isXr && PlayerRig != null && PlayerRig.RightHand != null)
            {
                Transform hand = PlayerRig.RightHand;
                ray = new Ray(hand.position, hand.forward);

                var right = InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.RightHand);
                if (right.isValid && right.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float trig))
                {
                    triggerNow = trig > 0.65f;
                }
            }
            else
            {
                Camera cam = PlayerRig != null && PlayerRig.PlayerCamera != null ? PlayerRig.PlayerCamera : Camera.main;
                if (cam == null) return;
                Vector2 mousePos = Mouse.current != null ? Mouse.current.position.ReadValue() : new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                ray = cam.ScreenPointToRay(mousePos);
                triggerNow = Mouse.current != null && Mouse.current.leftButton.isPressed;
            }

            MenuButtonEntry hitBtn = null;
            float hitDist = 4.5f;
            Vector3 hitPoint = ray.origin + ray.direction * hitDist;

            for (int i = 0; i < _allButtons.Count; i++)
            {
                MenuButtonEntry btn = _allButtons[i];
                if (!btn.Go.activeInHierarchy || btn.Collider == null) continue;
                if (btn.Collider.Raycast(ray, out RaycastHit hit, hitDist))
                {
                    hitDist = hit.distance;
                    hitPoint = hit.point;
                    hitBtn = btn;
                }
            }

            if (_hoveredButton != hitBtn)
            {
                if (_hoveredButton != null)
                {
                    _hoveredButton.Bg.color = _hoveredButton.IsSelected ? BtnActive : BtnNormal;
                }
                _hoveredButton = hitBtn;
                if (_hoveredButton != null)
                {
                    _hoveredButton.Bg.color = BtnHover;
                }
            }

            if (_laser != null)
            {
                _laser.enabled = isXr;
                if (isXr)
                {
                    _laser.SetPosition(0, ray.origin);
                    _laser.SetPosition(1, hitPoint);
                    _laser.startColor = hitBtn != null ? Color.white : AccentCyan;
                    _laser.endColor = hitBtn != null ? AccentCyan : new Color(0.2f, 0.6f, 0.9f, 0.35f);
                }
            }

            if (triggerNow && !_prevTriggerPressed && _hoveredButton != null)
            {
                PlayUiClickSound();
                _hoveredButton.OnClick?.Invoke();
            }
            _prevTriggerPressed = triggerNow;
        }

        private void PlayUiClickSound()
        {
            if (_blasterSystem == null) _blasterSystem = FindFirstObjectByType<VRBlasterSystem>();
            AudioClip clip = _blasterSystem != null && _blasterSystem.Arsenal != null
                ? _blasterSystem.Arsenal.UiClickSound
                : null;
            if (clip != null && _menuRoot != null)
            {
                BlasterBoltPool.PlayOneShot3D(_menuRoot.transform.position, clip, 0.55f, 2f, 20f);
            }
        }

        private void BuildMenuCanvas()
        {
            _menuRoot = new GameObject("VR_WorldSpace_Menu");
            _menuRoot.transform.SetParent(transform, false);

            var canvas = _menuRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            var rt = _menuRoot.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(920f, 800f);
            rt.localScale = Vector3.one * 0.0017f;

            // Main background panel
            var bg = _menuRoot.AddComponent<Image>();
            bg.color = PanelBg;

            // Header bar
            _headerText = CreateText(_menuRoot.transform, "Header", "BF2XR", 26, TextAnchor.MiddleLeft,
                new Vector2(0f, 275f), new Vector2(860f, 48f), AccentCyan);

            CreateText(_menuRoot.transform, "Hint", "Right A: Jump | Right B: Weapons | Left X: Reload | Left Grip: Board/Exit Vehicle | Left Trig: Grenade/Force/Boost",
                14, TextAnchor.MiddleLeft, new Vector2(0f, 232f), new Vector2(860f, 28f), new Color(0.75f, 0.85f, 0.95f));

            // 3x4 Map Grid (12 buttons)
            const int cols = 3;
            const int rows = 4;
            const float btnW = 274f;
            const float btnH = 66f;
            const float gapX = 16f;
            const float gapY = 14f;
            float startX = -((cols - 1) * (btnW + gapX)) * 0.5f;
            float startY = 162f;

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    Vector2 pos = new Vector2(startX + c * (btnW + gapX), startY - r * (btnH + gapY));
                    MenuButtonEntry entry = CreateButton(_menuRoot.transform, $"MapBtn_{r}_{c}", "Map", pos, new Vector2(btnW, btnH), 19, null);
                    _mapButtons.Add(entry);
                }
            }

            // Pagination, Spawn Vehicle, Vehicle Gallery, Character Gallery & Wi-Fi File Transfer row
            CreateButton(_menuRoot.transform, "PrevPageBtn", "< Prev", new Vector2(-396f, -150f), new Vector2(78f, 42f), 13, () =>
            {
                _pageIndex--;
                RefreshMenuState();
            });
            _pageText = CreateText(_menuRoot.transform, "PageText", "1 / 1", 13, TextAnchor.MiddleCenter,
                new Vector2(-312f, -150f), new Vector2(80f, 40f), Color.white);
            CreateButton(_menuRoot.transform, "NextPageBtn", "Next >", new Vector2(-228f, -150f), new Vector2(78f, 42f), 13, () =>
            {
                _pageIndex++;
                RefreshMenuState();
            });
            _spawnVehicleBtn = CreateButton(_menuRoot.transform, "SpawnVehicleBtn", "Spawn Vehicle", new Vector2(-86f, -150f), new Vector2(192f, 42f), 12, () =>
            {
                Bootstrapper?.Vehicles?.SpawnNextVehicleInFrontOfPlayer();
                SetMenuOpen(false);
            });
            CreateButton(_menuRoot.transform, "VehGalleryBtn", "Veh Gallery", new Vector2(80f, -150f), new Vector2(128f, 42f), 13, () =>
            {
                Bootstrapper?.LoadVehicleGallery();
                SetMenuOpen(false);
            });
            CreateButton(_menuRoot.transform, "CharGalleryBtn", "Char Gallery", new Vector2(216f, -150f), new Vector2(132f, 42f), 13, () =>
            {
                Bootstrapper?.LoadCharacterGallery();
                SetMenuOpen(false);
            });
            _wifiBtn = CreateButton(_menuRoot.transform, "WifiFilesBtn", "Wi-Fi Files", new Vector2(360f, -150f), new Vector2(140f, 42f), 13, () =>
            {
                Bootstrapper?.ToggleWifiFileServer();
                RefreshMenuState();
            });

            // Match, Era & Audio control row (5 buttons evenly spaced)
            CreateButton(_menuRoot.transform, "RematchBtn", "Rematch", new Vector2(-344f, -204f), new Vector2(160f, 42f), 16, () =>
            {
                if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();
                Conquest?.RestartMatch();
                SetMenuOpen(false);
            });
            _squadSizeBtn = CreateButton(_menuRoot.transform, "SquadSizeBtn", "Squads: 8v8", new Vector2(-172f, -204f), new Vector2(160f, 42f), 16, () =>
            {
                if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();
                Conquest?.CycleSquadSize();
                RefreshMenuState();
            });
            _eraBtn = CreateButton(_menuRoot.transform, "EraBtn", "Era: Auto (GCW)", new Vector2(0f, -204f), new Vector2(160f, 42f), 15, () =>
            {
                if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();
                Conquest?.CycleEraMode();
                RefreshMenuState();
            });
            _musicBtn = CreateButton(_menuRoot.transform, "MusicBtn", "Music: ON", new Vector2(172f, -204f), new Vector2(160f, 42f), 16, () =>
            {
                Bootstrapper?.MusicStreamer?.ToggleMusic();
                RefreshMenuState();
            });
            CreateButton(_menuRoot.transform, "NextTrackBtn", "Next Track", new Vector2(344f, -204f), new Vector2(160f, 42f), 16, () =>
            {
                Bootstrapper?.MusicStreamer?.NextTrack();
            });

            // Bottom comfort, HUD & performance bar (7 buttons evenly spaced)
            _turnBtn = CreateButton(_menuRoot.transform, "TurnModeBtn", "Turn: Snap 30°", new Vector2(-372f, -264f), new Vector2(116f, 50f), 13, () =>
            {
                if (PlayerRig != null)
                {
                    PlayerRig.UseSmoothTurn = !PlayerRig.UseSmoothTurn;
                    RefreshMenuState();
                }
            });

            _heightBtn = CreateButton(_menuRoot.transform, "HeightModeBtn", "Height: Seated", new Vector2(-248f, -264f), new Vector2(116f, 50f), 13, () =>
            {
                if (PlayerRig != null)
                {
                    PlayerRig.SetSeatedMode(!PlayerRig.SeatedMode);
                    RefreshMenuState();
                }
            });

            _speedBtn = CreateButton(_menuRoot.transform, "SpeedBtn", "Speed: Normal", new Vector2(-124f, -264f), new Vector2(116f, 50f), 13, () =>
            {
                if (PlayerRig != null)
                {
                    PlayerRig.MoveSpeed = PlayerRig.MoveSpeed > 8f ? 6.5f : 10.5f;
                    RefreshMenuState();
                }
            });

            _hudModeBtn = CreateButton(_menuRoot.transform, "HudModeBtn", "HUD: Visor", new Vector2(0f, -264f), new Vector2(116f, 50f), 13, () =>
            {
                if (_wristHud == null) _wristHud = FindFirstObjectByType<VRWristHUD>();
                _wristHud?.CyclePlacementMode();
                RefreshMenuState();
            });

            _perfBtn = CreateButton(_menuRoot.transform, "ShadowsBtn", "Shadows: ON", new Vector2(124f, -264f), new Vector2(116f, 50f), 13, () =>
            {
                Bootstrapper?.PerfOptimizer?.ToggleShadows();
                RefreshMenuState();
            });

            CreateButton(_menuRoot.transform, "ResetSpawnBtn", "Reset Spawn", new Vector2(248f, -264f), new Vector2(116f, 50f), 13, () =>
            {
                PlayerRig?.ResetToSpawn();
                SetMenuOpen(false);
            });

            CreateButton(_menuRoot.transform, "CloseBtn", "Close Menu", new Vector2(372f, -264f), new Vector2(116f, 50f), 13, () =>
            {
                SetMenuOpen(false);
            });

            _collisionBtn = CreateButton(_menuRoot.transform, "CollisionDebugBtn", "Coll: Visual", new Vector2(-360f, -324f), new Vector2(160f, 42f), 13, () =>
            {
                Bootstrapper?.CollisionDebug?.CycleMode();
                RefreshMenuState();
            });
            _flightPitchBtn = CreateButton(_menuRoot.transform, "FlightPitchBtn", "Pitch: Normal", new Vector2(-180f, -324f), new Vector2(160f, 42f), 13, () =>
            {
                VRVehicleController.InvertFlightPitch = !VRVehicleController.InvertFlightPitch;
                RefreshMenuState();
            });
            CreateText(_menuRoot.transform, "CollisionLegend",
                "F8 cycles collision. Cyan mesh, yellow fallback, green terrain, orange box, magenta sphere, red capsule.",
                12, TextAnchor.MiddleLeft, new Vector2(200f, -324f), new Vector2(480f, 42f), new Color(0.75f, 0.85f, 0.95f));

            _debugFlyBtn = CreateButton(_menuRoot.transform, "DebugFlyBtn", "Fly: Off", new Vector2(-300f, -372f), new Vector2(200f, 42f), 14, () =>
            {
                PlayerRig?.ToggleDebugFlyMode();
                RefreshMenuState();
            });
            CreateText(_menuRoot.transform, "DebugFlyHint",
                "F9. Look to aim, stick or WASD to move, sprint to go faster. Passes through colliders.",
                12, TextAnchor.MiddleLeft, new Vector2(160f, -372f), new Vector2(560f, 42f), new Color(0.75f, 0.85f, 0.95f));
        }

        private MenuButtonEntry CreateButton(Transform parent, string name, string label, Vector2 anchoredPos, Vector2 size, int fontSize, Action onClick)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);

            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            var img = go.AddComponent<Image>();
            img.color = BtnNormal;

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(size.x, size.y, 4f);
            col.isTrigger = true;

            Text txt = CreateText(go.transform, "Label", label, fontSize, TextAnchor.MiddleCenter, Vector2.zero, size - new Vector2(14f, 6f), Color.white);

            var entry = new MenuButtonEntry
            {
                Go = go,
                Bg = img,
                Label = txt,
                Collider = col,
                OnClick = onClick
            };
            _allButtons.Add(entry);
            return entry;
        }

        private Text CreateText(Transform parent, string name, string content, int fontSize, TextAnchor align, Vector2 pos, Vector2 size, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            var txt = go.AddComponent<Text>();
            txt.font = _font;
            txt.text = content;
            txt.fontSize = fontSize;
            txt.alignment = align;
            txt.color = color;
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Truncate;
            return txt;
        }

        private void BuildLaserPointer()
        {
            var go = new GameObject("VR_Menu_Laser");
            go.transform.SetParent(transform, false);
            _laser = go.AddComponent<LineRenderer>();
            _laser.positionCount = 2;
            _laser.startWidth = 0.006f;
            _laser.endWidth = 0.002f;
            _laser.useWorldSpace = true;
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            _laser.material = new Material(unlit) { color = AccentCyan };
            _laser.enabled = false;
        }

        private static string GetDisplayName(string relativeLvl)
        {
            if (FriendlyNames.TryGetValue(relativeLvl, out string pretty))
                return pretty;
            if (relativeLvl.EndsWith(".lvl", StringComparison.OrdinalIgnoreCase))
                return relativeLvl.Substring(0, relativeLvl.Length - 4);
            return relativeLvl;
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
    }
}
