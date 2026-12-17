using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using SWBF2VR.Conquest;
using SWBF2VR.Core;

namespace SWBF2VR.UI
{
    /// <summary>
    /// Compact diegetic tactical wrist HUD mounted on the player's left hand in VR
    /// (and neatly docked to the camera on desktop preview).
    /// Displays Health, Team Tickets, Command Posts, Kills, Active Capture progress, and Match Status.
    /// </summary>
    public class VRWristHUD : MonoBehaviour
    {
        public VRPlayerRig PlayerRig;
        public ConquestManager Conquest;

        private GameObject _hudRoot;
        private Image _bgImage;
        private Image _healthFill;
        private Text _healthText;
        private Text _ticketsText;
        private Text _statsText;
        private Text _captureText;
        private Image _captureBarFill;
        private GameObject _captureRow;
        private GameObject _forceRow;
        private Image _forceFill;
        private Text _forceText;
        private Text _statusBanner;
        private QuestPerformanceOptimizer _perfOptimizer;

        private Font _font;

        private void Start()
        {
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();

            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_font == null) _font = Resources.GetBuiltinResource<Font>("Arial.ttf");

            BuildHud();
        }

        private void LateUpdate()
        {
            if (_hudRoot == null) return;
            if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();

            AttachToActiveAnchor();
            UpdateDisplay();
        }

        private void AttachToActiveAnchor()
        {
            bool xr = IsXrRunning();
            if (xr && PlayerRig != null && PlayerRig.LeftHand != null)
            {
                if (_hudRoot.transform.parent != PlayerRig.LeftHand)
                {
                    _hudRoot.transform.SetParent(PlayerRig.LeftHand, false);
                    _hudRoot.transform.localPosition = new Vector3(0.055f, 0.06f, -0.05f);
                    _hudRoot.transform.localRotation = Quaternion.Euler(35f, 18f, 0f);
                    _hudRoot.transform.localScale = Vector3.one * 0.00042f;
                }
            }
            else if (PlayerRig != null && PlayerRig.PlayerCamera != null)
            {
                if (_hudRoot.transform.parent != PlayerRig.PlayerCamera.transform)
                {
                    _hudRoot.transform.SetParent(PlayerRig.PlayerCamera.transform, false);
                    _hudRoot.transform.localPosition = new Vector3(-0.34f, 0.21f, 0.65f);
                    _hudRoot.transform.localRotation = Quaternion.identity;
                    _hudRoot.transform.localScale = Vector3.one * 0.00055f;
                }
            }
        }

        private void UpdateDisplay()
        {
            if (Conquest == null) return;

            float hpFrac = Mathf.Clamp01(Conquest.PlayerHealth / Mathf.Max(1f, Conquest.MaxPlayerHealth));
            if (_healthFill != null)
            {
                _healthFill.rectTransform.localScale = new Vector3(hpFrac, 1f, 1f);
                _healthFill.color = hpFrac > 0.55f
                    ? new Color(0.22f, 0.90f, 0.45f)
                    : (hpFrac > 0.28f ? new Color(1f, 0.78f, 0.15f) : new Color(1f, 0.22f, 0.18f));
            }
            if (_healthText != null)
            {
                _healthText.text = $"HP {Mathf.CeilToInt(Conquest.PlayerHealth)}";
            }

            if (_bgImage != null)
            {
                float hitA = Conquest.PlayerHitFlashAlpha;
                _bgImage.color = Color.Lerp(new Color(0.04f, 0.07f, 0.13f, 0.86f), new Color(0.65f, 0.08f, 0.08f, 0.95f), hitA);
            }

            if (_ticketsText != null)
            {
                _ticketsText.text = $"{Conquest.Team1ShortName} {Conquest.Team1Tickets}   |   {Conquest.Team2ShortName} {Conquest.Team2Tickets}";
            }
            if (_statsText != null)
            {
                if (_perfOptimizer == null) _perfOptimizer = FindFirstObjectByType<QuestPerformanceOptimizer>();
                string fpsTag = _perfOptimizer != null ? $"   •   {_perfOptimizer.CurrentFps} FPS" : "";
                _statsText.text = $"CPs {Conquest.Team1CommandPosts}/{Conquest.TotalCommandPosts}   •   Kills {Conquest.PlayerKills}{fpsTag}";
            }

            // Show Force Energy bar whenever holding the Jedi Lightsaber (and not showing capture/end banner)
            VRLightsaber saber = VRLightsaber.ActiveInstance;
            bool showForce = saber != null && saber.IsEquipped && Conquest.PlayerActiveCP == null && string.IsNullOrEmpty(Conquest.MatchStatus);
            if (_forceRow != null) _forceRow.SetActive(showForce);
            if (showForce)
            {
                if (_forceFill != null)
                    _forceFill.rectTransform.localScale = new Vector3(saber.ForceFraction, 1f, 1f);
                if (_forceText != null)
                    _forceText.text = $"FORCE {Mathf.FloorToInt(saber.ForceEnergy)}";
            }

            CommandPostZone cp = Conquest.PlayerActiveCP;
            bool showCap = cp != null;
            if (_captureRow != null) _captureRow.SetActive(showCap);
            if (showCap)
            {
                float normalized = (cp.ControlValue + 1f) * 0.5f; // 0 = Red, 0.5 = Neutral, 1 = Blue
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

            if (_statusBanner != null)
            {
                bool hasStatus = !string.IsNullOrEmpty(Conquest.MatchStatus);
                _statusBanner.gameObject.SetActive(hasStatus);
                if (hasStatus)
                {
                    _statusBanner.text = Conquest.MatchStatus;
                    _statusBanner.color = Conquest.MatchStatus.StartsWith("V") ? new Color(0.3f, 0.88f, 1f) : new Color(1f, 0.3f, 0.25f);
                }
            }
        }

        private void BuildHud()
        {
            _hudRoot = new GameObject("VR_Wrist_HUD");
            _hudRoot.transform.SetParent(transform, false);

            var canvas = _hudRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            var rt = _hudRoot.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(360f, 190f);

            _bgImage = _hudRoot.AddComponent<Image>();
            _bgImage.color = new Color(0.04f, 0.07f, 0.13f, 0.86f);

            // Health bar
            var hpBg = CreateRect(_hudRoot.transform, "HP_Bg", new Vector2(0f, 62f), new Vector2(320f, 26f), new Color(0.12f, 0.16f, 0.22f));
            _healthFill = CreateRect(hpBg.transform, "HP_Fill", Vector2.zero, new Vector2(314f, 20f), new Color(0.22f, 0.90f, 0.45f));
            _healthFill.rectTransform.pivot = new Vector2(0f, 0.5f);
            _healthFill.rectTransform.anchoredPosition = new Vector2(-157f, 0f);
            _healthText = CreateText(hpBg.transform, "HP_Text", "HP 100", 18, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(310f, 24f), Color.white);

            // Tickets & CPs
            _ticketsText = CreateText(_hudRoot.transform, "Tickets", "BLUE 100   |   RED 100", 22, TextAnchor.MiddleCenter,
                new Vector2(0f, 22f), new Vector2(330f, 30f), new Color(0.85f, 0.94f, 1f));
            _statsText = CreateText(_hudRoot.transform, "Stats", "CPs 0/0   •   Kills 0", 18, TextAnchor.MiddleCenter,
                new Vector2(0f, -12f), new Vector2(330f, 26f), new Color(0.68f, 0.80f, 0.92f));

            // Capture progress row
            _captureRow = new GameObject("CaptureRow");
            _captureRow.transform.SetParent(_hudRoot.transform, false);
            var capRt = _captureRow.AddComponent<RectTransform>();
            capRt.anchoredPosition = new Vector2(0f, -58f);
            capRt.sizeDelta = new Vector2(320f, 44f);
            _captureText = CreateText(_captureRow.transform, "CapText", "CAPTURING", 15, TextAnchor.MiddleCenter,
                new Vector2(0f, 12f), new Vector2(320f, 20f), Color.white);
            var capBg = CreateRect(_captureRow.transform, "CapBg", new Vector2(0f, -10f), new Vector2(310f, 14f), new Color(0.14f, 0.18f, 0.24f));
            _captureBarFill = CreateRect(capBg.transform, "CapFill", Vector2.zero, new Vector2(304f, 10f), Color.cyan);
            _captureBarFill.rectTransform.pivot = new Vector2(0f, 0.5f);
            _captureBarFill.rectTransform.anchoredPosition = new Vector2(-152f, 0f);
            _captureRow.SetActive(false);

            // Jedi Force Energy bar (shown at bottom when wielding Lightsaber and not capturing)
            _forceRow = new GameObject("ForceRow");
            _forceRow.transform.SetParent(_hudRoot.transform, false);
            var forceRt = _forceRow.AddComponent<RectTransform>();
            forceRt.anchoredPosition = new Vector2(0f, -66f);
            forceRt.sizeDelta = new Vector2(320f, 24f);
            var forceBg = CreateRect(_forceRow.transform, "ForceBg", Vector2.zero, new Vector2(320f, 22f), new Color(0.08f, 0.14f, 0.24f));
            _forceFill = CreateRect(forceBg.transform, "ForceFill", Vector2.zero, new Vector2(314f, 16f), new Color(0.22f, 0.72f, 1.0f));
            _forceFill.rectTransform.pivot = new Vector2(0f, 0.5f);
            _forceFill.rectTransform.anchoredPosition = new Vector2(-157f, 0f);
            _forceText = CreateText(forceBg.transform, "ForceText", "FORCE 100", 14, TextAnchor.MiddleCenter, Vector2.zero, new Vector2(310f, 20f), Color.white);
            _forceRow.SetActive(false);

            // Victory/Defeat banner
            _statusBanner = CreateText(_hudRoot.transform, "StatusBanner", "", 30, TextAnchor.MiddleCenter,
                new Vector2(0f, -64f), new Vector2(330f, 40f), Color.cyan);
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
    }
}
