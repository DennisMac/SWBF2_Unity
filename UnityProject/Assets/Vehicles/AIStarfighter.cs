using UnityEngine;
using UnityEngine.Rendering;
using SWBF2VR.Core;
using SWBF2VR.Loader;

namespace SWBF2VR.Vehicles
{
    /// <summary>
    /// AI-piloted SWBF2 starfighter that dogfights in 3D space between capital ships,
    /// banks dramatically into turns, trails glowing engine exhaust, fires authentic faction lasers,
    /// and explodes into fiery debris when shot down.
    /// </summary>
    public class AIStarfighter : MonoBehaviour
    {
        public int Team { get; private set; } // 1 = Friendly (Rebels/Republic), 2 = Enemy (Empire/CIS)
        public string DisplayName { get; private set; }
        public bool IsAlive { get; private set; } = true;
        public float Health { get; private set; } = 160f;
        public float MaxHealth { get; private set; } = 160f;
        public Vector3 Velocity => _velocity;

        private SpaceBattleManager _manager;
        private BlasterBoltPool _boltPool;
        private VehicleDefinition _def;
        private WeaponDefinition _boltSpec;

        private Transform _visualRoot;
        private SphereCollider _hitCollider;
        private Vector3 _battleCenter;
        private float _battleRadius;
        private Vector3 _velocity;
        private Vector3 _patrolPoint;
        private Transform _targetTransform;
        private AIStarfighter _targetFighter;
        private float _thinkTimer;
        private float _fireCooldown;
        private float _evadeTimer;
        private float _currentBank;
        private float _cruiseSpeed;
        private float _turnRateDeg;

        public void Initialize(
            SpaceBattleManager manager,
            BlasterBoltPool boltPool,
            VehicleDefinition def,
            int team,
            Vector3 battleCenter,
            float battleRadius)
        {
            _manager = manager;
            _boltPool = boltPool;
            _def = def;
            Team = team;
            DisplayName = def != null ? def.DisplayName : (team == 1 ? "Allied Fighter" : "Enemy Fighter");
            _battleCenter = battleCenter;
            _battleRadius = Mathf.Max(550f, battleRadius);

            MaxHealth = def != null ? Mathf.Clamp(def.MaxHealth * 0.35f, 120f, 260f) : 160f;
            Health = MaxHealth;
            IsAlive = true;

            _cruiseSpeed = def != null ? Mathf.Clamp(def.MaxSpeed * 2.2f, 75f, 125f) : 95f;
            _turnRateDeg = def != null ? Mathf.Clamp(def.TurnSpeed * 0.9f, 55f, 88f) : 72f;

            Color boltCol = def != null
                ? def.PrimaryBoltColor
                : (team == 1 ? new Color(0.25f, 0.72f, 1.0f) : new Color(0.22f, 1.0f, 0.30f));

            _boltSpec = new WeaponDefinition
            {
                DisplayName = DisplayName + " Laser",
                BoltColor = boltCol,
                BoltSpeed = 240f,
                BoltLength = 7.5f,
                BoltRadius = 0.14f,
                IsExplosive = false
            };

            BuildVisuals(boltCol);
            PickNewPatrolPoint();
            _velocity = transform.forward * _cruiseSpeed;
            _thinkTimer = Random.Range(0.2f, 0.8f);
            _fireCooldown = Random.Range(0.8f, 2.0f);
        }

        private void BuildVisuals(Color accentColor)
        {
            var visGo = new GameObject("VisualRoot");
            visGo.transform.SetParent(transform, false);
            _visualRoot = visGo.transform;

            float hitRadius = 6.5f;
            if (_def != null && _def.Model != null && _def.Model.RenderMesh != null)
            {
                Bounds b = _def.Model.RenderMesh.bounds;
                var modelGo = new GameObject(_def.Model.Name);
                modelGo.transform.SetParent(_visualRoot, false);
                modelGo.transform.localPosition = -b.center;
                modelGo.AddComponent<MeshFilter>().sharedMesh = _def.Model.RenderMesh;
                modelGo.AddComponent<MeshRenderer>().sharedMaterials = _def.Model.Materials;
                hitRadius = Mathf.Clamp(b.extents.magnitude * 1.45f, 5.5f, 12.0f);
            }

            // Generous hit sphere so high-speed VR space dogfighting feels crisp & rewarding
            _hitCollider = gameObject.AddComponent<SphereCollider>();
            _hitCollider.radius = hitRadius;
            _hitCollider.isTrigger = false;

            // Glowing engine exhaust trail so dogfighting ships pop crisply against black space from 2km away
            var trailGo = new GameObject("EngineTrail");
            trailGo.transform.SetParent(_visualRoot, false);
            trailGo.transform.localPosition = new Vector3(0f, 0f, -3.2f);
            var tr = trailGo.AddComponent<TrailRenderer>();
            tr.time = 1.15f;
            tr.startWidth = 1.25f;
            tr.endWidth = 0.08f;
            tr.minVertexDistance = 1.5f;
            tr.shadowCastingMode = ShadowCastingMode.Off;
            tr.receiveShadows = false;
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            var trailMat = new Material(unlit);
            Color trailCol = Team == 1
                ? new Color(0.28f, 0.72f, 1.0f, 0.85f)
                : new Color(1.0f, 0.34f, 0.16f, 0.85f);
            trailMat.SetColor("_BaseColor", trailCol * 1.5f);
            trailMat.color = trailCol * 1.5f;
            tr.material = trailMat;
            tr.startColor = trailCol;
            tr.endColor = new Color(trailCol.r, trailCol.g, trailCol.b, 0f);
        }

        public void ApplyDamage(float damage, Vector3 hitPoint, int attackerTeam, bool fromPlayer)
        {
            if (!IsAlive || damage <= 0f || attackerTeam == Team) return;

            Health -= damage;
            _evadeTimer = 1.1f;
            _boltPool?.SpawnImpactFlash(hitPoint, new Color(1.0f, 0.72f, 0.22f), 2.8f, 0.18f, withLight: false);

            if (fromPlayer)
            {
                _manager?.NotifyPlayerSpaceHit();
            }

            if (Health <= 0f)
            {
                Explode(fromPlayer);
            }
        }

        private void Explode(bool killedByPlayer)
        {
            if (!IsAlive) return;
            IsAlive = false;

            Vector3 pos = transform.position;
            _boltPool?.SpawnImpactFlash(pos, new Color(1.0f, 0.52f, 0.12f), 16f, 0.65f, withLight: true);
            _boltPool?.SpawnImpactFlash(pos + Random.insideUnitSphere * 3f, new Color(1.0f, 0.92f, 0.60f), 9.5f, 0.38f, withLight: false);

            if (_manager != null && _manager.ExplosionClip != null)
            {
                BlasterBoltPool.PlayOneShot3D(pos, _manager.ExplosionClip, volume: 0.90f, minDist: 18f, maxDist: 450f, pitch: Random.Range(0.88f, 1.08f));
            }

            _manager?.NotifyFighterDestroyed(this, killedByPlayer);
            Destroy(gameObject);
        }

        private void Update()
        {
            if (!IsAlive) return;
            float dt = Mathf.Min(Time.deltaTime, 0.05f);

            _thinkTimer -= dt;
            _fireCooldown -= dt;
            if (_evadeTimer > 0f) _evadeTimer -= dt;

            if (_thinkTimer <= 0f)
            {
                _thinkTimer = Random.Range(0.75f, 1.45f);
                RefreshTarget();
            }

            Vector3 desiredPoint = _patrolPoint;
            bool hasLiveEnemy = false;

            if (_targetTransform != null)
            {
                if (_targetFighter != null && !_targetFighter.IsAlive)
                {
                    _targetTransform = null;
                    _targetFighter = null;
                }
                else
                {
                    desiredPoint = _targetTransform.position;
                    hasLiveEnemy = true;
                }
            }

            // If evading after taking fire, weave sharply to break pursuit
            if (_evadeTimer > 0f)
            {
                desiredPoint = transform.position + transform.forward * 120f + transform.right * (Mathf.Sin(Time.time * 4f) * 90f) + Vector3.up * 35f;
            }
            else if (!hasLiveEnemy && Vector3.SqrMagnitude(transform.position - _patrolPoint) < 120f * 120f)
            {
                PickNewPatrolPoint();
                desiredPoint = _patrolPoint;
            }

            // Keep squadrons flying inside the space battle arena
            Vector3 fromCenter = transform.position - _battleCenter;
            if (fromCenter.magnitude > _battleRadius)
            {
                desiredPoint = _battleCenter + Random.insideUnitSphere * (_battleRadius * 0.45f);
            }

            // Smooth 3D arcade starfighter steering with dramatic wing banking
            Vector3 toDesired = desiredPoint - transform.position;
            float dist = toDesired.magnitude;
            if (dist > 1f)
            {
                Vector3 desiredDir = toDesired / dist;
                Quaternion targetRot = Quaternion.LookRotation(desiredDir, Vector3.up);
                float maxStep = _turnRateDeg * dt;
                Quaternion nextRot = Quaternion.RotateTowards(transform.rotation, targetRot, maxStep);

                // Compute lateral turn angle to drive dramatic visual wing roll
                Vector3 localDir = transform.InverseTransformDirection(desiredDir);
                float targetBank = Mathf.Clamp(-localDir.x * 68f, -62f, 62f);
                _currentBank = Mathf.Lerp(_currentBank, targetBank, dt * 4.5f);

                transform.rotation = nextRot;
                if (_visualRoot != null)
                {
                    _visualRoot.localRotation = Quaternion.Euler(0f, 0f, _currentBank);
                }
            }

            float targetSpeed = hasLiveEnemy && dist < 240f ? _cruiseSpeed * 0.85f : _cruiseSpeed;
            _velocity = transform.forward * targetSpeed;
            transform.position += _velocity * dt;

            // Fire authentic laser burst when lined up within 14 degrees & 580m of an enemy
            if (hasLiveEnemy && _fireCooldown <= 0f && dist > 35f && dist < 580f && _boltPool != null)
            {
                Vector3 leadPos = desiredPoint;
                if (_targetFighter != null)
                {
                    leadPos += _targetFighter.Velocity * Mathf.Clamp(dist / 240f, 0f, 0.8f);
                }
                Vector3 aimDir = (leadPos - transform.position).normalized;
                if (Vector3.Angle(transform.forward, aimDir) < 14f)
                {
                    Vector3 muzzleL = transform.position + transform.forward * 4f - transform.right * 2.2f;
                    Vector3 muzzleR = transform.position + transform.forward * 4f + transform.right * 2.2f;
                    Quaternion spread = Quaternion.Euler(Random.Range(-2.2f, 2.2f), Random.Range(-2.2f, 2.2f), 0f);
                    Vector3 fireDir = (spread * aimDir).normalized;

                    float dmg = 16f;
                    _boltPool.FireBolt(muzzleL, fireDir, _boltSpec, ownerTeam: Team, damage: dmg, fromPlayer: false);
                    _boltPool.FireBolt(muzzleR, fireDir, _boltSpec, ownerTeam: Team, damage: dmg, fromPlayer: false);

                    if (_def != null && _def.PrimaryFireSound != null)
                    {
                        BlasterBoltPool.PlayOneShot3D(transform.position, _def.PrimaryFireSound,
                            volume: 0.45f, minDist: 16f, maxDist: 260f, pitch: Random.Range(0.92f, 1.08f));
                    }

                    _fireCooldown = Random.value < 0.65f ? 0.24f : Random.Range(1.2f, 2.4f);
                }
            }
        }

        private void RefreshTarget()
        {
            if (_manager == null) return;
            _manager.FindDogfightTarget(this, out _targetTransform, out _targetFighter);
        }

        private void PickNewPatrolPoint()
        {
            Vector3 offset = Random.insideUnitSphere * (_battleRadius * 0.65f);
            offset.y *= 0.45f;
            _patrolPoint = _battleCenter + offset;
        }
    }
}
