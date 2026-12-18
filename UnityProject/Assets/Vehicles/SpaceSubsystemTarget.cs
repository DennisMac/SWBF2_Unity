using UnityEngine;
using UnityEngine.Rendering;
using SWBF2VR.Core;
using SWBF2VR.Loader;

namespace SWBF2VR.Vehicles
{
    /// <summary>
    /// Destructible capital ship subsystem (Shield Generator, Bridge Tower, Main Engines,
    /// Comms/Sensor Array, Life Support) or active exterior turbolaser turret in Space Battles.
    /// Shows a long-range holographic objective marker, fires anti-fighter turbolaser bolts (if turret),
    /// and destroys its real SWBF2 world mesh with a massive explosion when HP reaches zero.
    /// </summary>
    public class SpaceSubsystemTarget : MonoBehaviour
    {
        public string DisplayLabel { get; private set; }
        public int Team { get; private set; } // 1 = Friendly Ship, 2 = Enemy Ship
        public bool IsTurret { get; private set; }
        public bool IsDestroyed { get; private set; }
        public float Health { get; private set; }
        public float MaxHealth { get; private set; }

        private SpaceBattleManager _manager;
        private BlasterBoltPool _boltPool;
        private GameObject _worldTargetGo;
        private SphereCollider _hitCollider;
        private GameObject _beaconRoot;
        private Material _beaconMat;
        private WeaponDefinition _turretBoltSpec;
        private float _turretFireCooldown;

        public void Initialize(
            SpaceTargetInfo info,
            SpaceBattleManager manager,
            BlasterBoltPool boltPool)
        {
            DisplayLabel = info.DisplayLabel;
            Team = info.Team;
            IsTurret = info.IsTurret;
            _worldTargetGo = info.TargetObject;
            _manager = manager;
            _boltPool = boltPool;

            MaxHealth = IsTurret ? 220f : 650f;
            Health = MaxHealth;
            IsDestroyed = false;

            transform.SetPositionAndRotation(info.Position, info.Rotation);

            // Generous hit volume so high-speed strafing runs & proton torpedoes connect cleanly
            _hitCollider = gameObject.AddComponent<SphereCollider>();
            _hitCollider.radius = IsTurret ? 11f : 22f;
            _hitCollider.isTrigger = false;

            Color boltCol = Team == 1 ? new Color(1.0f, 0.22f, 0.14f) : new Color(0.22f, 1.0f, 0.30f);
            _turretBoltSpec = new WeaponDefinition
            {
                DisplayName = "Capital Ship Turbolaser",
                BoltColor = boltCol,
                BoltSpeed = 200f,
                BoltLength = 14f,
                BoltRadius = 0.28f,
                IsExplosive = false
            };
            _turretFireCooldown = Random.Range(1.5f, 4.0f);

            BuildObjectiveBeacon();
        }

        private void BuildObjectiveBeacon()
        {
            // Highlight enemy objectives boldly; keep friendly ship markers subtle
            if (IsTurret && Team == 1) return;

            _beaconRoot = new GameObject("ObjectiveBeacon");
            _beaconRoot.transform.SetParent(transform, false);
            _beaconRoot.transform.localPosition = new Vector3(0f, IsTurret ? 10f : 24f, 0f);

            var diamond = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(diamond.GetComponent<Collider>());
            diamond.transform.SetParent(_beaconRoot.transform, false);
            diamond.transform.localRotation = Quaternion.Euler(45f, 0f, 45f);
            float sz = IsTurret ? 5.5f : 14f;
            diamond.transform.localScale = Vector3.one * sz;

            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            _beaconMat = new Material(unlit);
            Color c = Team == 2
                ? (IsTurret ? new Color(1.0f, 0.55f, 0.12f) : new Color(1.0f, 0.20f, 0.14f))
                : new Color(0.24f, 0.72f, 1.0f);
            _beaconMat.SetColor("_BaseColor", c * 1.8f);
            _beaconMat.color = c * 1.8f;

            var mr = diamond.GetComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.material = _beaconMat;
        }

        public void ApplyDamage(float damage, Vector3 hitPoint, int attackerTeam, bool fromPlayer)
        {
            if (IsDestroyed || damage <= 0f || attackerTeam == Team) return;

            Health = Mathf.Max(0f, Health - damage);
            _boltPool?.SpawnImpactFlash(hitPoint, new Color(1.0f, 0.65f, 0.18f), 6.5f, 0.24f, withLight: true);

            if (fromPlayer)
            {
                _manager?.NotifyPlayerSpaceHit();
            }

            if (Health <= 0f)
            {
                DestroySubsystem(fromPlayer);
            }
        }

        private void DestroySubsystem(bool destroyedByPlayer)
        {
            if (IsDestroyed) return;
            IsDestroyed = true;

            if (_hitCollider != null) _hitCollider.enabled = false;
            if (_beaconRoot != null) _beaconRoot.SetActive(false);
            if (_worldTargetGo != null) _worldTargetGo.SetActive(false);

            // Dramatic multi-stage capital ship explosion
            Vector3 pos = transform.position;
            float scale = IsTurret ? 14f : 32f;
            _boltPool?.SpawnImpactFlash(pos, new Color(1.0f, 0.48f, 0.10f), scale, 0.85f, withLight: true);
            _boltPool?.SpawnImpactFlash(pos + Random.insideUnitSphere * 8f, new Color(1.0f, 0.92f, 0.62f), scale * 0.65f, 0.55f, withLight: false);
            _boltPool?.SpawnImpactFlash(pos + Random.insideUnitSphere * 10f, new Color(1.0f, 0.35f, 0.08f), scale * 0.8f, 0.72f, withLight: false);

            if (_manager != null && _manager.ExplosionClip != null)
            {
                BlasterBoltPool.PlayOneShot3D(pos, _manager.ExplosionClip, volume: 1.0f, minDist: 30f, maxDist: 900f, pitch: IsTurret ? 1.0f : 0.78f);
            }

            _manager?.NotifySubsystemDestroyed(this, destroyedByPlayer);
        }

        private void Update()
        {
            if (IsDestroyed) return;
            float dt = Time.deltaTime;

            if (_beaconRoot != null)
            {
                _beaconRoot.transform.Rotate(0f, 55f * dt, 0f, Space.World);
            }

            // Active exterior turrets fire atmospheric turbolaser flak at enemy starfighters within 720m
            if (IsTurret && _manager != null && _boltPool != null)
            {
                _turretFireCooldown -= dt;
                if (_turretFireCooldown <= 0f)
                {
                    _turretFireCooldown = Random.Range(2.0f, 3.6f);
                    if (_manager.TryFindTurretTarget(transform.position, Team, 720f, out Vector3 targetPos))
                    {
                        Vector3 muzzle = transform.position + Vector3.up * 3.5f;
                        Vector3 dir = (targetPos - muzzle).normalized;
                        Quaternion spread = Quaternion.Euler(Random.Range(-3.2f, 3.2f), Random.Range(-3.2f, 3.2f), 0f);
                        _boltPool.FireBolt(muzzle, (spread * dir).normalized, _turretBoltSpec, ownerTeam: Team, damage: 22f, fromPlayer: false);
                    }
                }
            }
        }

        private void OnDestroy()
        {
            if (_beaconMat != null) Destroy(_beaconMat);
        }
    }
}
