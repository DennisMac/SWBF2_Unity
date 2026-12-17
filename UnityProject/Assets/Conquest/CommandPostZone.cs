using System;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;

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

        public void Initialize(string postName, int initialTeam)
        {
            PostName = postName;
            OwnerTeam = Mathf.Clamp(initialTeam, 0, 2);
            ControlValue = OwnerTeam == 1 ? 1f : (OwnerTeam == 2 ? -1f : 0f);
            BuildVisuals();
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
            for (int attempt = 0; attempt < 10; attempt++)
            {
                float angle = (attempt / 10f) * Mathf.PI * 2f + UnityEngine.Random.Range(-0.2f, 0.2f);
                float dist = attempt < 5 ? UnityEngine.Random.Range(2.0f, 4.0f) : UnityEngine.Random.Range(4.0f, Mathf.Min(7.0f, CaptureRadius * 0.75f));
                Vector3 candidate = transform.position + new Vector3(Mathf.Cos(angle) * dist, 0f, Mathf.Sin(angle) * dist);

                if (NavMesh.SamplePosition(candidate, out NavMeshHit navHit, 3.0f, NavMesh.AllAreas))
                {
                    candidate = navHit.position;
                }

                // Verify solid collider floor directly beneath candidate so players/bots never spawn over a void
                if (Physics.Raycast(candidate + Vector3.up * 1.6f, Vector3.down, out RaycastHit hit, 6.0f, ~0, QueryTriggerInteraction.Ignore)
                    && hit.normal.y >= 0.55f)
                {
                    Vector3 pt = hit.point + Vector3.up * 0.15f;
                    if (!Physics.CheckSphere(pt + Vector3.up * 1.0f, 0.26f, ~0, QueryTriggerInteraction.Ignore))
                    {
                        groundedPoint = pt;
                        return true;
                    }
                }
            }

            // Fallback right next to the CP center if solid floor exists directly underneath
            if (Physics.Raycast(transform.position + Vector3.up * 1.6f, Vector3.down, out RaycastHit centerHit, 6.0f, ~0, QueryTriggerInteraction.Ignore)
                && centerHit.normal.y >= 0.55f)
            {
                groundedPoint = centerHit.point + Vector3.up * 0.15f;
                return true;
            }

            groundedPoint = transform.position + Vector3.up * 0.25f;
            return false;
        }

        public Vector3 GetSpawnPoint()
        {
            return TryGetGroundedSpawnPoint(out Vector3 pt) ? pt : (transform.position + Vector3.up * 0.25f);
        }

        private void BuildVisuals()
        {
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");

            // Vertical holographic sky beam
            var beam = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            beam.name = "CP_HoloBeam";
            Destroy(beam.GetComponent<Collider>());
            beam.transform.SetParent(transform, false);
            beam.transform.localPosition = new Vector3(0f, 9f, 0f);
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

            // Floating rotating holo diamond
            var diamond = GameObject.CreatePrimitive(PrimitiveType.Cube);
            diamond.name = "CP_HoloDiamond";
            Destroy(diamond.GetComponent<Collider>());
            diamond.transform.SetParent(transform, false);
            diamond.transform.localPosition = new Vector3(0f, 3.2f, 0f);
            diamond.transform.localRotation = Quaternion.Euler(45f, 0f, 45f);
            diamond.transform.localScale = Vector3.one * 0.72f;
            var diaMr = diamond.GetComponent<MeshRenderer>();
            diaMr.shadowCastingMode = ShadowCastingMode.Off;
            diaMr.material = _beaconMat;
            _holoDiamond = diamond.transform;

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
                lr.SetPosition(i, new Vector3(Mathf.Cos(a) * CaptureRadius, 0.18f, Mathf.Sin(a) * CaptureRadius));
            }
            _ringMat = new Material(unlit);
            lr.material = _ringMat;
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
