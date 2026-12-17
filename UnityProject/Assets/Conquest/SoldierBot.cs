using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using SWBF2VR.Core;
using SWBF2VR.Loader;

namespace SWBF2VR.Conquest
{
    /// <summary>
    /// AI Soldier Bot using authentic skinned SWBF2 trooper armor (Stormtrooper / Clone Trooper),
    /// runtime NavMeshAgent navigation, procedural bone animation, and blaster combat.
    /// </summary>
    [RequireComponent(typeof(NavMeshAgent))]
    [RequireComponent(typeof(CapsuleCollider))]
    public class SoldierBot : MonoBehaviour
    {
        public int Team { get; private set; } // 1 = Friendly, 2 = Enemy
        public bool IsAlive { get; private set; } = true;
        public float Health { get; private set; } = 100f;
        public float MaxHealth = 100f;

        private ConquestManager _manager;
        private BlasterBoltPool _boltPool;
        private WeaponDefinition _weaponDef;
        private NavMeshAgent _agent;
        private CapsuleCollider _collider;

        // Visual & procedural skeleton references
        private Transform _visualRoot;
        private SkinnedMeshRenderer _smr;
        private Transform _leftThigh;
        private Transform _rightThigh;
        private Transform _spine;
        private Transform _rightArm;
        private Transform _muzzlePoint;
        private Quaternion _leftThighBase;
        private Quaternion _rightThighBase;
        private Quaternion _spineBase;
        private Quaternion _rightArmBase;

        // AI state
        private CommandPostZone _objectiveCP;
        private Transform _currentTarget;
        private float _aiThinkTimer;
        private float _fireCooldown;
        private float _strafePhase;
        private float _walkCycle;
        private float _deathTimer;
        private float _hitFlashTimer;
        private float _despawnDelay = 3.5f;

        private const float VisionRange = 52f;
        private const float PreferredCombatRange = 22f;

        public void Initialize(
            ConquestManager manager,
            BlasterBoltPool boltPool,
            int team,
            ImportedModel soldierModel,
            WeaponDefinition weaponDef)
        {
            _manager = manager;
            _boltPool = boltPool;
            Team = team;
            _weaponDef = weaponDef;
            Health = MaxHealth;
            IsAlive = true;

            _agent = GetComponent<NavMeshAgent>();
            _agent.speed = 4.6f;
            _agent.angularSpeed = 360f;
            _agent.acceleration = 14f;
            _agent.radius = 0.35f;
            _agent.height = 1.75f;
            _agent.stoppingDistance = 2.5f;
            _agent.obstacleAvoidanceType = ObstacleAvoidanceType.MedQualityObstacleAvoidance;

            _collider = GetComponent<CapsuleCollider>();
            _collider.radius = 0.38f;
            _collider.height = 1.78f;
            _collider.center = new Vector3(0f, 0.89f, 0f);

            BuildVisualRig(soldierModel, weaponDef);

            _strafePhase = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            _aiThinkTimer = UnityEngine.Random.Range(0.1f, 0.6f);
            _fireCooldown = UnityEngine.Random.Range(0.4f, 1.2f);
        }

        private void BuildVisualRig(ImportedModel soldierModel, WeaponDefinition weaponDef)
        {
            var visGo = new GameObject("VisualRoot");
            visGo.transform.SetParent(transform, false);
            _visualRoot = visGo.transform;

            Dictionary<string, Transform> bones = null;
            if (soldierModel != null && soldierModel.RenderMesh != null)
            {
                bones = MeshImporter.InstantiateSkinned(soldierModel, _visualRoot, out _smr);

                // Ensure character feet sit cleanly on ground Y=0
                Bounds b = soldierModel.RenderMesh.bounds;
                if (b.size.y > 0.2f && b.min.y < -0.05f)
                {
                    _visualRoot.localPosition = new Vector3(0f, -b.min.y, 0f);
                }
            }
            else
            {
                // Clean team-colored fallback trooper silhouette
                var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                Destroy(body.GetComponent<Collider>());
                body.transform.SetParent(_visualRoot, false);
                body.transform.localPosition = new Vector3(0f, 0.92f, 0f);
                body.transform.localScale = new Vector3(0.55f, 0.90f, 0.45f);
                Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                body.GetComponent<MeshRenderer>().material = new Material(lit)
                {
                    color = Team == 1 ? new Color(0.22f, 0.52f, 0.92f) : new Color(0.88f, 0.88f, 0.90f)
                };
            }

            if (bones != null && bones.Count > 0)
            {
                _leftThigh = FindBone(bones, "bone_l_thigh", "l_thigh");
                _rightThigh = FindBone(bones, "bone_r_thigh", "r_thigh");
                _spine = FindBone(bones, "bone_a_spine", "bone_b_spine", "spine");
                _rightArm = FindBone(bones, "bone_r_upperarm", "r_upperarm");

                if (_leftThigh != null) _leftThighBase = _leftThigh.localRotation;
                if (_rightThigh != null) _rightThighBase = _rightThigh.localRotation;
                if (_spine != null) _spineBase = _spine.localRotation;
                if (_rightArm != null) _rightArmBase = _rightArm.localRotation;
            }

            // Attach SWBF2 rifle to weapon bone (or chest right side) + muzzle transform
            Transform weaponAnchor = bones != null ? FindBone(bones, "hp_weapons", "bone_r_hand") : null;
            var gunHolder = new GameObject("BotWeapon");
            if (weaponAnchor != null)
            {
                gunHolder.transform.SetParent(weaponAnchor, false);
            }
            else
            {
                gunHolder.transform.SetParent(_visualRoot, false);
                gunHolder.transform.localPosition = new Vector3(0.24f, 1.28f, 0.22f);
            }

            if (weaponDef != null && weaponDef.Model != null && weaponDef.Model.RenderMesh != null)
            {
                var gunModel = new GameObject("GunMesh");
                gunModel.transform.SetParent(gunHolder.transform, false);
                gunModel.transform.localPosition = weaponDef.ModelPositionOffset;
                gunModel.transform.localEulerAngles = weaponDef.ModelRotationOffsetEuler;
                gunModel.AddComponent<MeshFilter>().sharedMesh = weaponDef.Model.RenderMesh;
                gunModel.AddComponent<MeshRenderer>().sharedMaterials = weaponDef.Model.Materials;
            }

            var muzzleGo = new GameObject("BotMuzzle");
            muzzleGo.transform.SetParent(_visualRoot, false);
            muzzleGo.transform.localPosition = new Vector3(0.22f, 1.38f, 0.65f);
            _muzzlePoint = muzzleGo.transform;

            // Subtle glowing team chevron overhead so you can tell Friend (Blue) vs Foe (Red) cleanly in VR
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.name = "TeamPip";
            Destroy(marker.GetComponent<Collider>());
            marker.transform.SetParent(transform, false);
            marker.transform.localPosition = new Vector3(0f, 2.08f, 0f);
            marker.transform.localRotation = Quaternion.Euler(45f, 45f, 45f);
            marker.transform.localScale = Vector3.one * 0.14f;
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            var mr = marker.GetComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.material = new Material(unlit)
            {
                color = Team == 1 ? new Color(0.2f, 0.72f, 1f) : new Color(1f, 0.22f, 0.18f)
            };
        }

        private static Transform FindBone(Dictionary<string, Transform> bones, params string[] candidates)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                if (bones.TryGetValue(candidates[i], out Transform exact)) return exact;
            }
            foreach (var kv in bones)
            {
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (kv.Key.IndexOf(candidates[i], StringComparison.OrdinalIgnoreCase) >= 0) return kv.Value;
                }
            }
            return null;
        }

        public Vector3 GetTargetAimPoint()
        {
            return transform.position + Vector3.up * 1.28f;
        }

        public void ApplyDamage(float amount, Vector3 hitPoint, Vector3 impulseDir, int attackerTeam, bool fromPlayer)
        {
            if (!IsAlive || attackerTeam == Team) return;

            // Headshot bonus (above y = 1.48m relative to feet)
            bool headshot = (hitPoint.y - transform.position.y) > 1.48f;
            float finalDamage = headshot ? amount * 2.0f : amount;
            Health -= finalDamage;
            _hitFlashTimer = 0.12f;

            if (fromPlayer)
            {
                _manager?.NotifyPlayerHit(headshot);
            }

            if (Health <= 0f)
            {
                Die(impulseDir, fromPlayer);
            }
        }

        private void Die(Vector3 impulseDir, bool killedByPlayer)
        {
            if (!IsAlive) return;
            IsAlive = false;
            _deathTimer = 0f;

            if (_agent != null && _agent.enabled)
            {
                _agent.isStopped = true;
                _agent.enabled = false;
            }
            if (_collider != null) _collider.enabled = false;

            Transform pip = transform.Find("TeamPip");
            if (pip != null) pip.gameObject.SetActive(false);

            _manager?.NotifyBotKilled(this, killedByPlayer);
        }

        private void Update()
        {
            float dt = Time.deltaTime;

            if (!IsAlive)
            {
                _deathTimer += dt;
                // Smooth topple-over death animation
                float fallT = Mathf.Clamp01(_deathTimer / 0.45f);
                if (_visualRoot != null)
                {
                    _visualRoot.localRotation = Quaternion.Euler(Mathf.SmoothStep(0f, 86f, fallT), 0f, 0f);
                }
                if (_deathTimer >= _despawnDelay)
                {
                    Destroy(gameObject);
                }
                return;
            }

            if (_hitFlashTimer > 0f)
            {
                _hitFlashTimer -= dt;
            }

            _fireCooldown -= dt;
            _aiThinkTimer -= dt;

            if (_aiThinkTimer <= 0f)
            {
                _aiThinkTimer = UnityEngine.Random.Range(0.35f, 0.65f);
                EvaluateTargetAndObjective();
            }

            UpdateCombatAndMovement(dt);
            UpdateProceduralAnimation(dt);
        }

        private void EvaluateTargetAndObjective()
        {
            if (_manager == null) return;

            // 1. Acquire closest visible enemy (enemy bot or VR player)
            _currentTarget = _manager.FindNearestVisibleEnemy(this, VisionRange);

            // 2. Pick an objective Command Post to attack or defend
            if (_objectiveCP == null || (_objectiveCP.OwnerTeam == Team && UnityEngine.Random.value < 0.45f))
            {
                _objectiveCP = _manager.PickObjectiveForTeam(Team, transform.position);
            }
        }

        private void UpdateCombatAndMovement(float dt)
        {
            if (_agent == null || !_agent.enabled || !_agent.isOnNavMesh) return;

            if (_currentTarget != null)
            {
                Vector3 targetPos = _currentTarget.position;
                Vector3 toTarget = targetPos - transform.position;
                float dist = toTarget.magnitude;

                // Face target smoothly
                Vector3 flatDir = new Vector3(toTarget.x, 0f, toTarget.z);
                if (flatDir.sqrMagnitude > 0.01f)
                {
                    Quaternion desired = Quaternion.LookRotation(flatDir);
                    transform.rotation = Quaternion.Slerp(transform.rotation, desired, dt * 8f);
                }

                // Maintain firing distance or advance toward CP while engaging
                if (dist > PreferredCombatRange)
                {
                    _agent.isStopped = false;
                    _agent.SetDestination(targetPos);
                }
                else if (dist < 7f)
                {
                    _agent.isStopped = false;
                    Vector3 backOff = transform.position - flatDir.normalized * 4f;
                    _agent.SetDestination(backOff);
                }
                else
                {
                    // Gentle tactical strafe while shooting
                    Vector3 side = Vector3.Cross(Vector3.up, flatDir.normalized) * Mathf.Sin(Time.time * 1.4f + _strafePhase) * 2.5f;
                    _agent.isStopped = false;
                    _agent.SetDestination(transform.position + side);
                }

                // Fire glowing blaster bolts with authentic Star Wars slight spread
                if (_fireCooldown <= 0f && dist <= VisionRange && _boltPool != null && _weaponDef != null)
                {
                    Vector3 muzzlePos = _muzzlePoint != null ? _muzzlePoint.position : (transform.position + Vector3.up * 1.35f + transform.forward * 0.5f);
                    Vector3 aimPoint = targetPos;
                    if (_currentTarget.TryGetComponent<SoldierBot>(out var targetBot))
                    {
                        aimPoint = targetBot.GetTargetAimPoint();
                    }
                    else
                    {
                        // Aim at player chest/shoulders slightly below HMD eyes
                        aimPoint = targetPos - Vector3.up * 0.25f;
                    }

                    Vector3 dir = (aimPoint - muzzlePos).normalized;
                    Quaternion inaccuracy = Quaternion.Euler(
                        UnityEngine.Random.Range(-3.2f, 3.2f),
                        UnityEngine.Random.Range(-3.2f, 3.2f),
                        0f);
                    dir = (inaccuracy * dir).normalized;

                    _boltPool.FireBolt(muzzlePos, dir, _weaponDef, ownerTeam: Team, damage: 14f, fromPlayer: false);
                    if (_weaponDef.FireSound != null)
                    {
                        BlasterBoltPool.PlayOneShot3D(muzzlePos, _weaponDef.FireSound, 0.35f, 2f, 45f, UnityEngine.Random.Range(0.92f, 1.08f));
                    }

                    // Burst rhythm: quick shots with brief pauses
                    _fireCooldown = UnityEngine.Random.value < 0.72f
                        ? Mathf.Max(0.24f, _weaponDef.ShotDelay * 1.8f)
                        : UnityEngine.Random.Range(0.75f, 1.4f);
                }
            }
            else if (_objectiveCP != null)
            {
                Vector3 dest = _objectiveCP.transform.position;
                if (Vector3.SqrMagnitude(dest - transform.position) > 9f)
                {
                    _agent.isStopped = false;
                    _agent.SetDestination(dest);
                }
                else
                {
                    _agent.isStopped = true;
                }
            }
        }

        private void UpdateProceduralAnimation(float dt)
        {
            float speed = (_agent != null && _agent.enabled) ? _agent.velocity.magnitude : 0f;
            if (speed > 0.2f)
            {
                _walkCycle += dt * speed * 2.6f;
                float swing = Mathf.Sin(_walkCycle) * 28f;
                if (_leftThigh != null) _leftThigh.localRotation = _leftThighBase * Quaternion.Euler(swing, 0f, 0f);
                if (_rightThigh != null) _rightThigh.localRotation = _rightThighBase * Quaternion.Euler(-swing, 0f, 0f);
            }
            else
            {
                if (_leftThigh != null) _leftThigh.localRotation = Quaternion.Slerp(_leftThigh.localRotation, _leftThighBase, dt * 8f);
                if (_rightThigh != null) _rightThigh.localRotation = Quaternion.Slerp(_rightThigh.localRotation, _rightThighBase, dt * 8f);
            }

            // Subtle recoil / hit flinch on spine
            if (_spine != null)
            {
                float flinch = _hitFlashTimer > 0f ? -14f : 0f;
                _spine.localRotation = Quaternion.Slerp(_spine.localRotation, _spineBase * Quaternion.Euler(flinch, 0f, 0f), dt * 14f);
            }
        }
    }
}
