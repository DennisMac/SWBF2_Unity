using System;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using SWBF2VR.Loader;

namespace SWBF2VR.Conquest
{
    /// <summary>
    /// Live capturable SWBF2 Command Post with glowing hologram beacon & capture ring.
    /// Team 0 = Neutral (White), Team 1 = Friendly/Republic (Blue), Team 2 = Enemy/Empire (Red).
    /// </summary>
    public class CommandPostZone : MonoBehaviour
    {
        public string PostName;
        public int OwnerTeam; // 0 = Neutral, 1 = Friendly, 2 = Enemy
        public float CaptureRadius = 9.0f;
        public float CaptureSpeed = 0.22f; // ~4.5s to capture from neutral

        /// <summary>
        /// Ranges from -1 (fully Team 2 / Enemy) through 0 (Neutral) to +1 (fully Team 1 / Friendly).
        /// </summary>
        public float ControlValue { get; private set; }
        public bool IsContested { get; private set; }
        public bool PlayerInside { get; private set; }

        public event Action<CommandPostZone, int, int> OnOwnerChanged;

        private static readonly Color ColorNeutral = new Color(0.92f, 0.94f, 0.98f, 0.85f);
        private static readonly Color ColorFriendly = new Color(0.18f, 0.62f, 1.0f, 0.90f);
        private static readonly Color ColorEnemy = new Color(1.0f, 0.20f, 0.16f, 0.90f);

        private Material _beaconMat;
        private Material _ringMat;
        private Transform _holoDiamond;
        private GameObject _team1IconGo;
        private GameObject _team2IconGo;
        private GameObject _neutralIconGo;
        private bool _visualsBuilt;

        public void Initialize(
            string postName,
            int initialTeam,
            WeaponArsenalLoader arsenal = null,
            SwbfFaction team1Faction = SwbfFaction.Rebels,
            SwbfFaction team2Faction = SwbfFaction.Empire)
        {
            PostName = postName;
            OwnerTeam = Mathf.Clamp(initialTeam, 0, 2);
            ControlValue = OwnerTeam == 1 ? 1f : (OwnerTeam == 2 ? -1f : 0f);
            if (!_visualsBuilt)
            {
                BuildVisuals(arsenal, team1Faction, team2Faction);
                _visualsBuilt = true;
            }
            UpdateOwnerIconVisibility();
            UpdateVisualColor();
        }

        public void SetOwnerTeam(int team)
        {
            OwnerTeam = Mathf.Clamp(team, 0, 2);
            ControlValue = OwnerTeam == 1 ? 1f : (OwnerTeam == 2 ? -1f : 0f);
            UpdateOwnerIconVisibility();
            UpdateVisualColor();
        }

        public void TickCapture(float dt, int team1Units, int team2Units, bool playerInside)
        {
            PlayerInside = playerInside;
            IsContested = team1Units > 0 && team2Units > 0;

            if (!IsContested && (team1Units > 0 || team2Units > 0))
            {
                int diff = team1Units - team2Units;
                float rate = CaptureSpeed * Mathf.Clamp(Mathf.Abs(diff), 1, 3);
                float dir = Mathf.Sign(diff);

                ControlValue = Mathf.Clamp(ControlValue + dir * rate * dt, -1f, 1f);

                int newOwner = OwnerTeam;
                if (ControlValue >= 0.99f) newOwner = 1;
                else if (ControlValue <= -0.99f) newOwner = 2;
                else if (OwnerTeam == 1 && ControlValue <= 0f) newOwner = 0;
                else if (OwnerTeam == 2 && ControlValue >= 0f) newOwner = 0;

                if (newOwner != OwnerTeam)
                {
                    int old = OwnerTeam;
                    OwnerTeam = newOwner;
                    UpdateOwnerIconVisibility();
                    OnOwnerChanged?.Invoke(this, old, newOwner);
                }
            }

            if (_holoDiamond != null)
            {
                _holoDiamond.Rotate(0f, 65f * dt, 0f, Space.World);
                Vector3 p = _holoDiamond.localPosition;
                p.y = 3.2f + Mathf.Sin(Time.time * 2.4f) * 0.22f;
                _holoDiamond.localPosition = p;
            }

            UpdateVisualColor();
        }

        public bool TryGetGroundedSpawnPoint(out Vector3 groundedPoint)
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                float angle = (attempt / 12f) * Mathf.PI * 2f + UnityEngine.Random.Range(-0.2f, 0.2f);
                float dist = attempt < 6 ? UnityEngine.Random.Range(2.4f, 4.4f) : UnityEngine.Random.Range(4.4f, Mathf.Min(7.5f, CaptureRadius * 0.8f));
                Vector3 candidate = transform.position + new Vector3(Mathf.Cos(angle) * dist, 0f, Mathf.Sin(angle) * dist);

                if (NavMesh.SamplePosition(candidate, out NavMeshHit navHit, 3.0f, NavMesh.AllAreas))
                {
                    candidate = navHit.position;
                }

                // Verify solid world floor (ignoring CP pedestal, bots, droids, vehicles, and player)
                if (TryRaycastWorldFloor(candidate, out Vector3 floorPt))
                {
                    Vector3 pt = floorPt + Vector3.up * 0.30f;
                    if (!Physics.CheckSphere(pt + Vector3.up * 1.0f, 0.30f, ~0, QueryTriggerInteraction.Ignore))
                    {
                        groundedPoint = pt;
                        return true;
                    }
                }
            }

            // Fallback right next to the CP center if solid world floor exists
            if (TryRaycastWorldFloor(transform.position + transform.right * 2.2f, out Vector3 centerFloor))
            {
                groundedPoint = centerFloor + Vector3.up * 0.30f;
                return true;
            }

            groundedPoint = transform.position + Vector3.up * 0.35f;
            return false;
        }

        private bool TryRaycastWorldFloor(Vector3 samplePos, out Vector3 floorPoint)
        {
            RaycastHit[] hits = Physics.RaycastAll(samplePos + Vector3.up * 2.2f, Vector3.down, 7.5f, ~0, QueryTriggerInteraction.Ignore);
            float bestY = float.MinValue;
            bool found = false;

            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i].collider;
                if (c == null || hits[i].normal.y < 0.55f) continue;
                if (c.transform.IsChildOf(transform)) continue;
                if (c.GetComponentInParent<SoldierBot>() != null) continue;
                if (c.GetComponentInParent<SupportDroidStation>() != null) continue;
                if (c.GetComponentInParent<SWBF2VR.Core.VRPlayerRig>() != null) continue;
                if (c.GetComponentInParent<SWBF2VR.Vehicles.VRVehicleController>() != null) continue;

                if (hits[i].point.y > bestY)
                {
                    bestY = hits[i].point.y;
                    floorPoint = hits[i].point;
                    found = true;
                }
            }

            if (found)
            {
                floorPoint = new Vector3(samplePos.x, bestY, samplePos.z);
                return true;
            }
            floorPoint = samplePos;
            return false;
        }

        public Vector3 GetSpawnPoint()
        {
            return TryGetGroundedSpawnPoint(out Vector3 pt) ? pt : (transform.position + Vector3.up * 0.25f);
        }

        private void BuildVisuals(WeaponArsenalLoader arsenal, SwbfFaction team1Faction, SwbfFaction team2Faction)
        {
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");

            // Ground the authentic retail Command Post pedestal cleanly onto the floor right at the CP center
            float floorLocalY = 0f;
            if (Physics.Raycast(transform.position + Vector3.up * 2.2f, Vector3.down, out RaycastHit floorHit, 8f, ~0, QueryTriggerInteraction.Ignore)
                && floorHit.normal.y >= 0.55f)
            {
                floorLocalY = floorHit.point.y - transform.position.y;
            }

            if (arsenal != null && arsenal.CommandPostModel != null && arsenal.CommandPostModel.RenderMesh != null)
            {
                ImportedModel cpModel = arsenal.CommandPostModel;
                Bounds b = cpModel.RenderMesh.bounds;
                var baseGo = new GameObject("CP_Pedestal_" + cpModel.Name);
                baseGo.transform.SetParent(transform, false);
                baseGo.transform.localPosition = new Vector3(-b.center.x, floorLocalY - b.min.y, -b.center.z);
                baseGo.AddComponent<MeshFilter>().sharedMesh = cpModel.RenderMesh;
                baseGo.AddComponent<MeshRenderer>().sharedMaterials = cpModel.Materials;

                // Low collider around the pedestal base so players/bots step around it cleanly
                var cap = baseGo.AddComponent<CapsuleCollider>();
                cap.radius = Mathf.Clamp(Mathf.Max(b.extents.x, b.extents.z) * 0.72f, 0.55f, 1.35f);
                cap.height = Mathf.Clamp(b.size.y, 0.6f, 2.2f);
                cap.center = new Vector3(b.center.x, b.min.y + cap.height * 0.5f, b.center.z);
            }

            // Vertical holographic sky beam rising from the center of the Command Post pedestal
            var beam = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            beam.name = "CP_HoloBeam";
            Destroy(beam.GetComponent<Collider>());
            beam.transform.SetParent(transform, false);
            beam.transform.localPosition = new Vector3(0f, floorLocalY + 9f, 0f);
            beam.transform.localScale = new Vector3(0.32f, 9f, 0.32f);
            var beamMr = beam.GetComponent<MeshRenderer>();
            beamMr.shadowCastingMode = ShadowCastingMode.Off;
            beamMr.receiveShadows = false;
            _beaconMat = new Material(unlit);
            _beaconMat.SetFloat("_Surface", 1f);
            _beaconMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            _beaconMat.SetFloat("_DstBlend", (float)BlendMode.One);
            _beaconMat.SetFloat("_ZWrite", 0f);
            _beaconMat.renderQueue = (int)RenderQueue.Transparent;
            beamMr.material = _beaconMat;

            // Floating rotating holo faction emblem (real SWBF2 faction icon when captured, diamond when neutral)
            var holoRoot = new GameObject("CP_HoloIconRoot");
            holoRoot.transform.SetParent(transform, false);
            holoRoot.transform.localPosition = new Vector3(0f, floorLocalY + 3.2f, 0f);
            _holoDiamond = holoRoot.transform;

            _team1IconGo = BuildFactionIconChild(holoRoot.transform, GetIconModel(arsenal, team1Faction), "Holo_Team1");
            _team2IconGo = BuildFactionIconChild(holoRoot.transform, GetIconModel(arsenal, team2Faction), "Holo_Team2");

            var neutralDiamond = GameObject.CreatePrimitive(PrimitiveType.Cube);
            neutralDiamond.name = "Holo_Neutral";
            Destroy(neutralDiamond.GetComponent<Collider>());
            neutralDiamond.transform.SetParent(holoRoot.transform, false);
            neutralDiamond.transform.localRotation = Quaternion.Euler(45f, 0f, 45f);
            neutralDiamond.transform.localScale = Vector3.one * 0.72f;
            var diaMr = neutralDiamond.GetComponent<MeshRenderer>();
            diaMr.shadowCastingMode = ShadowCastingMode.Off;
            diaMr.material = _beaconMat;
            _neutralIconGo = neutralDiamond;

            // Ground capture ring
            var ringGo = new GameObject("CP_CaptureRing");
            ringGo.transform.SetParent(transform, false);
            var lr = ringGo.AddComponent<LineRenderer>();
            const int segs = 36;
            lr.positionCount = segs + 1;
            lr.useWorldSpace = false;
            lr.loop = true;
            lr.startWidth = 0.14f;
            lr.endWidth = 0.14f;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            for (int i = 0; i <= segs; i++)
            {
                float a = (i / (float)segs) * Mathf.PI * 2f;
                lr.SetPosition(i, new Vector3(Mathf.Cos(a) * CaptureRadius, floorLocalY + 0.18f, Mathf.Sin(a) * CaptureRadius));
            }
            _ringMat = new Material(unlit);
            lr.material = _ringMat;
        }

        private GameObject BuildFactionIconChild(Transform parent, ImportedModel iconModel, string name)
        {
            if (iconModel == null || iconModel.RenderMesh == null) return null;
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            Bounds b = iconModel.RenderMesh.bounds;
            float maxDim = Mathf.Max(b.size.x, b.size.y, b.size.z);
            float scale = maxDim > 0.01f ? Mathf.Clamp(1.35f / maxDim, 0.35f, 3.0f) : 1f;
            go.transform.localScale = Vector3.one * scale;
            go.transform.localPosition = -b.center * scale;
            go.AddComponent<MeshFilter>().sharedMesh = iconModel.RenderMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            Material[] mats = new Material[Mathf.Max(1, iconModel.RenderMesh.subMeshCount)];
            for (int i = 0; i < mats.Length; i++) mats[i] = _beaconMat;
            mr.sharedMaterials = mats;
            return go;
        }

        private static ImportedModel GetIconModel(WeaponArsenalLoader arsenal, SwbfFaction faction)
        {
            if (arsenal == null) return null;
            return faction switch
            {
                SwbfFaction.Republic => arsenal.RepublicIconModel,
                SwbfFaction.CIS => arsenal.CisIconModel,
                SwbfFaction.Rebels => arsenal.RebelIconModel,
                _ => arsenal.EmpireIconModel
            };
        }

        private void UpdateOwnerIconVisibility()
        {
            bool showT1 = OwnerTeam == 1 && _team1IconGo != null;
            bool showT2 = OwnerTeam == 2 && _team2IconGo != null;
            if (_team1IconGo != null) _team1IconGo.SetActive(showT1);
            if (_team2IconGo != null) _team2IconGo.SetActive(showT2);
            if (_neutralIconGo != null) _neutralIconGo.SetActive(!showT1 && !showT2);
        }

        private void UpdateVisualColor()
        {
            Color col = ControlValue >= 0f
                ? Color.Lerp(ColorNeutral, ColorFriendly, ControlValue)
                : Color.Lerp(ColorNeutral, ColorEnemy, -ControlValue);

            if (IsContested && Mathf.Sin(Time.time * 12f) > 0f)
            {
                col = Color.yellow;
            }

            if (_beaconMat != null)
            {
                Color beamCol = new Color(col.r, col.g, col.b, 0.35f);
                _beaconMat.SetColor("_BaseColor", beamCol);
                _beaconMat.color = beamCol;
            }
            if (_ringMat != null)
            {
                _ringMat.SetColor("_BaseColor", col);
                _ringMat.color = col;
            }
        }

        private void OnDestroy()
        {
            if (_beaconMat != null) Destroy(_beaconMat);
            if (_ringMat != null) Destroy(_ringMat);
        }
    }
}
