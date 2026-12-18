using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;
using SWBF2VR.Core;
using SWBF2VR.Loader;
using SWBF2VR.Vehicles;

namespace SWBF2VR.Conquest
{
    public enum SupportDroidType
    {
        Medical,
        Ammo
    }

    /// <summary>
    /// Authentic SWBF2 Command Post support droid:
    /// - Medical Droid (FX-7, com_item_healthrecharge): restores player HP & repairs nearby piloted vehicle hull.
    /// - Weapon Gonk Droid (GNK, com_item_weaponrecharge): refills player weapon ammo, restores Force energy,
    ///   and plays iconic retail "GONK!" SFX from sound/common.bnk.
    /// </summary>
    public class SupportDroidStation : MonoBehaviour
    {
        public SupportDroidType DroidType { get; private set; }
        public float RechargeRadius = 4.6f;

        private ConquestManager _conquest;
        private CommandPostZone _ownerCP;
        private VRPlayerRig _playerRig;
        private VRBlasterSystem _blaster;
        private WeaponArsenalLoader _arsenal;

        private Transform _visualRoot;
        private Transform _floatingIcon;
        private Material _ringMat;
        private float _animSeed;
        private float _sfxCooldown;
        private float _ambientGonkTimer;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        public void Initialize(
            SupportDroidType droidType,
            WeaponArsenalLoader arsenal,
            ConquestManager conquest,
            VRPlayerRig playerRig,
            VRBlasterSystem blaster,
            CommandPostZone ownerCP = null)
        {
            DroidType = droidType;
            _arsenal = arsenal;
            _conquest = conquest;
            _ownerCP = ownerCP;
            _playerRig = playerRig;
            _blaster = blaster;
            RechargeRadius = droidType == SupportDroidType.Medical ? 2.3f : 4.6f;
            _animSeed = Random.Range(0f, 10f);
            _ambientGonkTimer = Random.Range(8f, 18f);

            BuildVisuals();
        }

        private void BuildVisuals()
        {
            ImportedModel droidModel = _arsenal != null
                ? (DroidType == SupportDroidType.Medical ? _arsenal.MedicalDroidModel : _arsenal.AmmoDroidModel)
                : null;
            ImportedModel iconModel = _arsenal != null
                ? (DroidType == SupportDroidType.Medical ? _arsenal.HealthIconModel : _arsenal.AmmoIconModel)
                : null;

            Color accentColor = DroidType == SupportDroidType.Medical
                ? new Color(0.18f, 0.95f, 0.45f, 0.85f)
                : new Color(1.0f, 0.72f, 0.16f, 0.85f);

            var visGo = new GameObject(DroidType == SupportDroidType.Medical ? "FX7_MedicalDroid" : "GNK_AmmoDroid");
            visGo.transform.SetParent(transform, false);
            _visualRoot = visGo.transform;

            float modelHeight = 1.45f;
            if (droidModel != null && droidModel.RenderMesh != null)
            {
                Bounds b = droidModel.RenderMesh.bounds;
                modelHeight = Mathf.Clamp(b.size.y, 0.9f, 2.4f);

                var meshGo = new GameObject(droidModel.Name);
                meshGo.transform.SetParent(_visualRoot, false);
                meshGo.transform.localPosition = new Vector3(-b.center.x, -b.min.y, -b.center.z);
                meshGo.AddComponent<MeshFilter>().sharedMesh = droidModel.RenderMesh;
                meshGo.AddComponent<MeshRenderer>().sharedMaterials = droidModel.Materials;
            }
            else
            {
                // Clean silhouette fallback if ingame.lvl wasn't present
                var body = GameObject.CreatePrimitive(DroidType == SupportDroidType.Medical ? PrimitiveType.Cylinder : PrimitiveType.Cube);
                Destroy(body.GetComponent<Collider>());
                body.transform.SetParent(_visualRoot, false);
                body.transform.localPosition = new Vector3(0f, 0.65f, 0f);
                body.transform.localScale = DroidType == SupportDroidType.Medical
                    ? new Vector3(0.45f, 0.65f, 0.45f)
                    : new Vector3(0.55f, 0.85f, 0.72f);
                Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                body.GetComponent<MeshRenderer>().material = new Material(lit)
                {
                    color = DroidType == SupportDroidType.Medical ? new Color(0.75f, 0.80f, 0.85f) : new Color(0.42f, 0.44f, 0.48f)
                };
            }

            // Solid capsule so player & bots walk naturally around the droid
            var col = gameObject.AddComponent<CapsuleCollider>();
            col.radius = 0.48f;
            col.height = Mathf.Max(1.2f, modelHeight);
            col.center = new Vector3(0f, col.height * 0.5f, 0f);

            // Subtle glowing holographic floor pad ring
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            var ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            ring.name = "RechargeHalo";
            Destroy(ring.GetComponent<Collider>());
            ring.transform.SetParent(transform, false);
            ring.transform.localPosition = new Vector3(0f, 0.025f, 0f);
            ring.transform.localScale = new Vector3(1.55f, 0.012f, 1.55f);
            var ringMr = ring.GetComponent<MeshRenderer>();
            ringMr.shadowCastingMode = ShadowCastingMode.Off;
            ringMr.receiveShadows = false;
            _ringMat = new Material(unlit);
            _ringMat.SetColor(BaseColorId, accentColor * 1.1f);
            _ringMat.color = accentColor * 1.1f;
            ringMr.material = _ringMat;

            // Floating rotating holographic icon above the droid (retail com_icon_health / com_icon_ammo or clean beacon)
            var iconRoot = new GameObject("FloatingIcon");
            iconRoot.transform.SetParent(transform, false);
            iconRoot.transform.localPosition = new Vector3(0f, modelHeight + 0.55f, 0f);
            _floatingIcon = iconRoot.transform;

            if (iconModel != null && iconModel.RenderMesh != null)
            {
                var iconMesh = new GameObject(iconModel.Name);
                iconMesh.transform.SetParent(_floatingIcon, false);
                Bounds ib = iconModel.RenderMesh.bounds;
                float scale = ib.size.y > 0.01f ? Mathf.Clamp(0.42f / ib.size.y, 0.25f, 1.5f) : 0.6f;
                iconMesh.transform.localScale = Vector3.one * scale;
                iconMesh.transform.localPosition = -ib.center * scale;
                iconMesh.AddComponent<MeshFilter>().sharedMesh = iconModel.RenderMesh;
                var imr = iconMesh.AddComponent<MeshRenderer>();
                imr.shadowCastingMode = ShadowCastingMode.Off;
                imr.sharedMaterials = iconModel.Materials;
            }
            else
            {
                var pip = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Destroy(pip.GetComponent<Collider>());
                pip.transform.SetParent(_floatingIcon, false);
                pip.transform.localScale = Vector3.one * 0.22f;
                var pmr = pip.GetComponent<MeshRenderer>();
                pmr.shadowCastingMode = ShadowCastingMode.Off;
                var pMat = new Material(unlit);
                pMat.SetColor(BaseColorId, accentColor * 1.6f);
                pMat.color = accentColor * 1.6f;
                pmr.material = pMat;
            }
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            _sfxCooldown = Mathf.Max(0f, _sfxCooldown - dt);

            // Subtle droid idle animation & spinning holo icon
            float t = Time.time + _animSeed;
            if (_visualRoot != null)
            {
                if (DroidType == SupportDroidType.Medical)
                {
                    _visualRoot.localRotation = Quaternion.Euler(0f, Mathf.Sin(t * 1.15f) * 28f, 0f);
                }
                else
                {
                    // Iconic subtle Gonk droid idle sway
                    _visualRoot.localRotation = Quaternion.Euler(0f, 0f, Mathf.Sin(t * 2.1f) * 3.2f);
                }
            }
            if (_floatingIcon != null)
            {
                _floatingIcon.Rotate(0f, 65f * dt, 0f, Space.Self);
                Vector3 lp = _floatingIcon.localPosition;
                lp.y += Mathf.Sin(t * 2.6f) * 0.0005f;
                _floatingIcon.localPosition = lp;
            }

            // Visually reflect whether this Medical Droid's Command Post is controlled by the player's team
            if (DroidType == SupportDroidType.Medical && _ringMat != null)
            {
                bool activeForPlayer = _ownerCP == null || _ownerCP.OwnerTeam == 1;
                Color ringCol = activeForPlayer
                    ? new Color(0.20f, 1.0f, 0.48f, 0.90f)
                    : new Color(0.35f, 0.16f, 0.16f, 0.55f);
                _ringMat.SetColor(BaseColorId, ringCol);
                _ringMat.color = ringCol;
            }

            if (_playerRig == null) return;
            float distSq = Vector3.SqrMagnitude(_playerRig.transform.position - transform.position);

            // Occasional ambient "GONK!" when the player walks within 16m of a Weapon Gonk
            if (DroidType == SupportDroidType.Ammo && distSq < 16f * 16f)
            {
                _ambientGonkTimer -= dt;
                if (_ambientGonkTimer <= 0f)
                {
                    _ambientGonkTimer = Random.Range(14f, 26f);
                    PlayGonkVoice(volume: 0.48f);
                }
            }

            if (distSq > RechargeRadius * RechargeRadius) return;

            if (DroidType == SupportDroidType.Medical)
            {
                TickMedicalStation(dt);
            }
            else
            {
                TickAmmoStation(dt);
            }
        }

        private void TickMedicalStation(float dt)
        {
            // Only heal when the player's team (Team 1) controls this Command Post
            if (_ownerCP != null && _ownerCP.OwnerTeam != 1) return;

            bool healed = false;

            if (_conquest != null && _conquest.PlayerHealth < _conquest.MaxPlayerHealth - 0.1f)
            {
                _conquest.HealPlayer(30f * dt);
                healed = true;
            }

            if (_playerRig.IsInVehicle && _playerRig.ActiveVehicle != null)
            {
                VRVehicleController veh = _playerRig.ActiveVehicle;
                if (veh.CurrentHealth < veh.MaxHealth - 0.5f)
                {
                    veh.RepairHull(45f * dt);
                    healed = true;
                }
            }

            if (healed && _sfxCooldown <= 0f)
            {
                _sfxCooldown = 0.65f;
                if (_arsenal != null && _arsenal.MedicalHealSound != null)
                {
                    BlasterBoltPool.PlayOneShot3D(transform.position + Vector3.up * 1.1f, _arsenal.MedicalHealSound,
                        volume: 0.45f, minDist: 1.5f, maxDist: 18f, pitch: Random.Range(0.96f, 1.06f));
                }
                PulseHaptic(XRNode.LeftHand, 0.15f, 0.05f);
            }
        }

        private void TickAmmoStation(float dt)
        {
            bool resupplied = false;

            if (_blaster != null && _blaster.RefillAmmoFromDroid())
            {
                resupplied = true;
            }

            VRLightsaber saber = VRLightsaber.ActiveInstance;
            if (saber != null && saber.IsEquipped && saber.ForceEnergy < saber.MaxForce - 0.5f)
            {
                saber.RestoreForceEnergy(32f * dt);
                resupplied = true;
            }

            if (resupplied && _sfxCooldown <= 0f)
            {
                _sfxCooldown = 1.6f;
                PlayGonkVoice(volume: 0.72f);
                if (_arsenal != null && _arsenal.ReloadSound != null)
                {
                    BlasterBoltPool.PlayOneShot3D(transform.position + Vector3.up * 1.0f, _arsenal.ReloadSound,
                        volume: 0.55f, minDist: 1.5f, maxDist: 20f);
                }
                PulseHaptic(XRNode.RightHand, 0.22f, 0.06f);
            }
        }

        private void PlayGonkVoice(float volume)
        {
            if (_arsenal == null) return;
            AudioClip gonk = WeaponArsenalLoader.PickRandom(_arsenal.GonkSounds);
            if (gonk != null)
            {
                BlasterBoltPool.PlayOneShot3D(transform.position + Vector3.up * 0.9f, gonk,
                    volume: volume, minDist: 2f, maxDist: 28f, pitch: Random.Range(0.95f, 1.06f));
            }
        }

        private static void PulseHaptic(XRNode node, float amp, float dur)
        {
            var dev = InputDevices.GetDeviceAtXRNode(node);
            if (dev.isValid && dev.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
            {
                dev.SendHapticImpulse(0, amp, dur);
            }
        }

        private void OnDestroy()
        {
            if (_ringMat != null) Destroy(_ringMat);
        }
    }
}
