using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using SWBF2VR.Core;
using SWBF2VR.Loader;

namespace SWBF2VR.Conquest
{
    public enum BotClass
    {
        Assault,
        Sniper,
        Heavy
    }

    /// <summary>
    /// AI Soldier Bot using authentic skinned SWBF2 trooper armor (Stormtrooper / Scout / Clone Trooper),
    /// runtime NavMeshAgent navigation, procedural bone animation, and blaster/sniper/rocket combat.
    /// </summary>
    [RequireComponent(typeof(NavMeshAgent))]
    [RequireComponent(typeof(CapsuleCollider))]
    public class SoldierBot : MonoBehaviour
    {
        public int Team { get; private set; } // 1 = Friendly, 2 = Enemy
        public BotClass Role { get; private set; } = BotClass.Assault;
        public bool IsDroid { get; private set; }
        public bool IsAlive { get; private set; } = true;
        public CommandPostZone ObjectiveCP => _objectiveCP;
        public float Health { get; private set; } = 100f;
        public float MaxHealth = 100f;

        private ConquestManager _manager;
        private BlasterBoltPool _boltPool;
        private WeaponDefinition _weaponDef;
        private AudioClip[] _droidHitSounds;
        private NavMeshAgent _agent;
        private CapsuleCollider _collider;

        // Visual & skeletal animation references
        private Transform _visualRoot;
        private SkinnedMeshRenderer _smr;
        private SwbfHumanAnimator _humanAnimator;
        private Transform _leftThigh;
        private Transform _rightThigh;
        private Transform _spine;
        private Transform _muzzlePoint;
        private Quaternion _leftThighBase;
        private Quaternion _rightThighBase;
        private Quaternion _spineBase;

        // AI state
        private CommandPostZone _objectiveCP;
        private Transform _currentTarget;
        private Vector3 _prevTargetPos;
        private Vector3 _estimatedTargetVel;
        private bool _hasPrevTargetPos;
        private float _aiThinkTimer;
        private float _fireCooldown;
        private float _strafePhase;
        private float _walkCycle;
        private float _deathTimer;
        private float _hitFlashTimer;
        private float _despawnDelay = 3.5f;
        private float _knockbackTimer;
        private Vector3 _knockbackVelocity;

        private float _visionRange = 52f;
        private float _preferredCombatRange = 22f;
        private float _aimSpreadDeg = 3.2f;
        private float _boltDamage = 14f;

        public void Initialize(
            ConquestManager manager,
            BlasterBoltPool boltPool,
            int team,
            BotClass role,
            ImportedModel soldierModel,
            WeaponDefinition weaponDef,
            SwbfHumanAnimLibrary animLib = null,
            bool isDroid = false,
            AudioClip[] droidHitSounds = null)
        {
            _manager = manager;
            _boltPool = boltPool;
            Team = team;
            Role = role;
            _weaponDef = weaponDef;
            IsDroid = isDroid;
            _droidHitSounds = droidHitSounds;

            switch (role)
            {
                case BotClass.Sniper:
                    MaxHealth = 80f;
                    _visionRange = 78f;
                    _preferredCombatRange = 44f;
                    _aimSpreadDeg = 1.1f;
                    _boltDamage = 26f;
                    break;
                case BotClass.Heavy:
                    MaxHealth = 125f;
                    _visionRange = 56f;
                    _preferredCombatRange = 28f;
                    _aimSpreadDeg = 2.1f;
                    _boltDamage = 45f;
                    break;
                default:
                    MaxHealth = 100f;
                    _visionRange = 50f;
                    _preferredCombatRange = 24f;
                    _aimSpreadDeg = 2.8f;
                    _boltDamage = 14f;
                    break;
            }

            Health = MaxHealth;
            IsAlive = true;

            _agent = GetComponent<NavMeshAgent>();
            _agent.speed = role == BotClass.Heavy ? 5.4f : (role == BotClass.Sniper ? 6.5f : 6.2f);
            _agent.angularSpeed = 360f;
            _agent.acceleration = 18f;
            _agent.radius = 0.35f;
            _agent.height = 1.75f;
            _agent.stoppingDistance = 2.5f;
            _agent.obstacleAvoidanceType = ObstacleAvoidanceType.MedQualityObstacleAvoidance;

            _collider = GetComponent<CapsuleCollider>();
            _collider.radius = 0.38f;
            _collider.height = 1.78f;
            _collider.center = new Vector3(0f, 0.89f, 0f);

            BuildVisualRig(soldierModel, weaponDef, animLib);

            _strafePhase = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            _aiThinkTimer = UnityEngine.Random.Range(0.1f, 0.6f);
            _fireCooldown = UnityEngine.Random.Range(0.4f, 1.2f);
        }

        private void BuildVisualRig(ImportedModel soldierModel, WeaponDefinition weaponDef, SwbfHumanAnimLibrary animLib)
        {
            var visGo = new GameObject("VisualRoot");
            visGo.transform.SetParent(transform, false);
            _visualRoot = visGo.transform;

            Dictionary<string, Transform> bones = null;
            if (soldierModel != null && soldierModel.RenderMesh != null)
            {
                bones = MeshImporter.InstantiateSkinned(soldierModel, _visualRoot, out _smr);

                if (animLib != null && animLib.IsValid && bones != null && bones.Count > 0)
                {
                    // Real SWBF2 ZAABIN animations already place bone_root at true standing height (~1.0m) with feet at Y=0
                    _humanAnimator = gameObject.AddComponent<SwbfHumanAnimator>();
                    _humanAnimator.Initialize(bones, animLib, Role == BotClass.Heavy);
                }
                else
                {
                    // Static bind-pose fallback: keep feet on ground Y=0
                    Bounds b = soldierModel.RenderMesh.bounds;
                    if (b.size.y > 0.2f && b.min.y < -0.05f)
                    {
                        _visualRoot.localPosition = new Vector3(0f, -b.min.y, 0f);
                    }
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

            if (_humanAnimator == null && bones != null && bones.Count > 0)
            {
                _leftThigh = FindBone(bones, "bone_l_thigh", "l_thigh");
                _rightThigh = FindBone(bones, "bone_r_thigh", "r_thigh");
                _spine = FindBone(bones, "bone_a_spine", "bone_b_spine", "spine");

                if (_leftThigh != null) _leftThighBase = _leftThigh.localRotation;
                if (_rightThigh != null) _rightThighBase = _rightThigh.localRotation;
                if (_spine != null) _spineBase = _spine.localRotation;
            }

            // Attach SWBF2 rifle to hp_weapons bone (or chest right side) + muzzle transform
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
            muzzleGo.transform.SetParent(gunHolder.transform, false);
            muzzleGo.transform.localPosition = weaponDef != null ? weaponDef.MuzzleLocalPosition : new Vector3(0f, 0.04f, 0.55f);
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
            _humanAnimator?.TriggerHit();

            if (IsDroid && _droidHitSounds != null && _droidHitSounds.Length > 0)
            {
                AudioClip clank = WeaponArsenalLoader.PickRandom(_droidHitSounds);
                if (clank != null)
                {
                    BlasterBoltPool.PlayOneShot3D(hitPoint, clank, 0.72f, 2f, 40f, UnityEngine.Random.Range(0.92f, 1.12f));
                }
            }

            if (fromPlayer)
            {
                _manager?.NotifyPlayerHit(headshot);
                // Immediately turn & return fire when shot by the VR player
                if (Team == 2 && _manager != null && _manager.PlayerRig != null && _manager.PlayerRig.PlayerCamera != null)
                {
                    _currentTarget = _manager.PlayerRig.PlayerCamera.transform;
                    _hasPrevTargetPos = false;
                    _fireCooldown = Mathf.Min(_fireCooldown, 0.22f);
                }
            }

            if (Health <= 0f)
            {
                Die(impulseDir, fromPlayer);
            }
        }

        /// <summary>
        /// Launches this soldier backward in an arc (used by Jedi Force Push),
        /// temporarily suspending NavMeshAgent and cleanly landing/warping back onto the NavMesh.
        /// </summary>
        public void ApplyForcePush(Vector3 launchVelocity, float damage, int attackerTeam, bool fromPlayer)
        {
            if (!IsAlive || attackerTeam == Team) return;

            _knockbackVelocity = launchVelocity;
            _knockbackTimer = 0.85f;
            if (_agent != null && _agent.enabled)
            {
                _agent.enabled = false;
            }

            ApplyDamage(damage, transform.position + Vector3.up * 1.0f, launchVelocity.normalized, attackerTeam, fromPlayer);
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

            _humanAnimator?.TriggerDeath();
            _manager?.NotifyBotKilled(this, killedByPlayer);
        }

        private void Update()
        {
            float dt = Time.deltaTime;

            if (!IsAlive)
            {
                if (_knockbackTimer > 0f)
                {
                    TickKnockbackArc(dt);
                }
                _deathTimer += dt;
                if (_humanAnimator != null)
                {
                    _humanAnimator.Tick(dt, Vector3.zero, transform.forward, false);
                }
                else
                {
                    // Fallback topple-over death animation if ZAABIN library wasn't loaded
                    float fallT = Mathf.Clamp01(_deathTimer / 0.45f);
                    if (_visualRoot != null)
                    {
                        _visualRoot.localRotation = Quaternion.Euler(Mathf.SmoothStep(0f, 86f, fallT), 0f, 0f);
                    }
                }
                if (_deathTimer >= _despawnDelay)
                {
                    Destroy(gameObject);
                }
                return;
            }

            if (_knockbackTimer > 0f)
            {
                TickKnockbackArc(dt);
                _humanAnimator?.Tick(dt, Vector3.zero, transform.forward, false);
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
                _aiThinkTimer = UnityEngine.Random.Range(0.40f, 0.70f);
                EvaluateTargetAndObjective();
            }

            UpdateCombatAndMovement(dt);
            UpdateProceduralAnimation(dt);
        }

        private void EvaluateTargetAndObjective()
        {
            if (_manager == null) return;

            // 1. Acquire closest visible enemy (enemy bot or VR player)
            Transform prevTarget = _currentTarget;
            _currentTarget = _manager.FindNearestVisibleEnemy(this, _visionRange);
            if (_currentTarget != prevTarget)
            {
                _hasPrevTargetPos = false;
                _estimatedTargetVel = Vector3.zero;
            }

            // 2. Spread across posts. Defenders mostly stay; they rarely all peel off to the same attack.
            if (_objectiveCP == null || (_objectiveCP.OwnerTeam == Team && UnityEngine.Random.value < 0.08f))
            {
                _objectiveCP = _manager.PickObjectiveForTeam(Team, transform.position, this);
            }
        }

        private void UpdateCombatAndMovement(float dt)
        {
            if (_agent == null || !_agent.enabled || !_agent.isOnNavMesh) return;

            if (_currentTarget != null)
            {
                Vector3 targetPos = _currentTarget.position;
                if (_hasPrevTargetPos && dt > 0.0001f)
                {
                    Vector3 instantVel = (targetPos - _prevTargetPos) / dt;
                    if (instantVel.sqrMagnitude < 45f * 45f)
                    {
                        _estimatedTargetVel = Vector3.Lerp(_estimatedTargetVel, instantVel, dt * 8f);
                    }
                }
                _prevTargetPos = targetPos;
                _hasPrevTargetPos = true;

                Vector3 toTarget = targetPos - transform.position;
                float dist = toTarget.magnitude;

                // Face target
                Vector3 flatDir = new Vector3(toTarget.x, 0f, toTarget.z);
                if (flatDir.sqrMagnitude > 0.01f)
                {
                    Quaternion desired = Quaternion.LookRotation(flatDir);
                    transform.rotation = Quaternion.Slerp(transform.rotation, desired, dt * 8f);
                }

                // Hold a personal slot on a ring around the target so a squad does not stack on one point.
                Vector3 flatNorm = flatDir.sqrMagnitude > 0.01f ? flatDir.normalized : transform.forward;
                Vector3 sideAxis = Vector3.Cross(Vector3.up, flatNorm);
                float slot = Mathf.Sin(_strafePhase) * 8f;
                Vector3 holdPoint = targetPos - flatNorm * (_preferredCombatRange * 0.9f) + sideAxis * slot;

                if (dist > _preferredCombatRange + 6f)
                {
                    _agent.isStopped = false;
                    _agent.SetDestination(holdPoint);
                }
                else if (dist < _preferredCombatRange * 0.55f)
                {
                    _agent.isStopped = false;
                    _agent.SetDestination(transform.position - flatNorm * 5f + sideAxis * slot);
                }
                else
                {
                    Vector3 side = sideAxis * Mathf.Sin(Time.time * 1.2f + _strafePhase) * 2.2f;
                    _agent.isStopped = false;
                    _agent.SetDestination(transform.position + side);
                }

                // Fire glowing blaster/sniper/rocket projectiles with subtle target-lead prediction
                if (_fireCooldown <= 0f && dist <= _visionRange && _boltPool != null && _weaponDef != null)
                {
                    Vector3 muzzlePos = _muzzlePoint != null ? _muzzlePoint.position : (transform.position + Vector3.up * 1.35f + transform.forward * 0.5f);
                    Vector3 aimPoint = targetPos;
                    if (_currentTarget.TryGetComponent<SoldierBot>(out var targetBot))
                    {
                        aimPoint = targetBot.GetTargetAimPoint();
                    }
                    else
                    {
                        aimPoint = targetPos - Vector3.up * 0.22f;
                    }

                    // Gentle lead prediction for moving targets so shots track running/strafing players accurately
                    float boltSpeed = Mathf.Max(25f, _weaponDef.BoltSpeed);
                    float leadTime = Mathf.Clamp(dist / boltSpeed, 0f, 0.45f) * 0.65f;
                    aimPoint += _estimatedTargetVel * leadTime;

                    Vector3 dir = (aimPoint - muzzlePos).normalized;
                    Quaternion inaccuracy = Quaternion.Euler(
                        UnityEngine.Random.Range(-_aimSpreadDeg, _aimSpreadDeg),
                        UnityEngine.Random.Range(-_aimSpreadDeg, _aimSpreadDeg),
                        0f);
                    dir = (inaccuracy * dir).normalized;

                    _boltPool.FireBolt(muzzlePos, dir, _weaponDef, ownerTeam: Team, damage: _boltDamage, fromPlayer: false);
                    _humanAnimator?.TriggerShoot();
                    if (_weaponDef.FireSound != null)
                    {
                        BlasterBoltPool.PlayOneShot3D(muzzlePos, _weaponDef.FireSound, 0.35f, 2f, 55f, UnityEngine.Random.Range(0.92f, 1.08f));
                    }

                    if (Role == BotClass.Heavy)
                    {
                        _fireCooldown = UnityEngine.Random.Range(3.0f, 4.4f);
                    }
                    else if (Role == BotClass.Sniper)
                    {
                        _fireCooldown = UnityEngine.Random.Range(1.7f, 2.5f);
                    }
                    else
                    {
                        _fireCooldown = UnityEngine.Random.value < 0.72f
                            ? Mathf.Max(0.24f, _weaponDef.ShotDelay * 1.7f)
                            : UnityEngine.Random.Range(0.7f, 1.3f);
                    }
                }
            }
            else if (_objectiveCP != null)
            {
                Vector3 radial = new Vector3(Mathf.Cos(_strafePhase), 0f, Mathf.Sin(_strafePhase));
                Vector3 dest = _objectiveCP.transform.position + radial * 8f;
                if (Vector3.SqrMagnitude(dest - transform.position) > 16f)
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

        private void TickKnockbackArc(float dt)
        {
            _knockbackTimer -= dt;
            _knockbackVelocity.y -= 18f * dt;
            Vector3 step = _knockbackVelocity * dt;
            float dist = step.magnitude;

            // Stop horizontal flight if hitting a solid wall
            if (dist > 0.001f && Physics.Raycast(transform.position + Vector3.up * 0.9f, step / dist, out RaycastHit wallHit, dist + 0.35f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!wallHit.transform.IsChildOf(transform))
                {
                    _knockbackVelocity.x *= -0.15f;
                    _knockbackVelocity.z *= -0.15f;
                    step.x = 0f;
                    step.z = 0f;
                }
            }

            Vector3 nextPos = transform.position + step;

            // Ground check while descending
            if (_knockbackVelocity.y < 0f && Physics.Raycast(nextPos + Vector3.up * 0.6f, Vector3.down, out RaycastHit groundHit, 1.0f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!groundHit.transform.IsChildOf(transform))
                {
                    nextPos.y = groundHit.point.y;
                    _knockbackVelocity.y = 0f;
                    _knockbackVelocity.x *= 0.4f;
                    _knockbackVelocity.z *= 0.4f;
                    _knockbackTimer = Mathf.Min(_knockbackTimer, 0.15f);
                }
            }

            transform.position = nextPos;

            if (_knockbackTimer <= 0f && IsAlive && _agent != null)
            {
                if (NavMesh.SamplePosition(transform.position, out NavMeshHit navHit, 4.5f, NavMesh.AllAreas))
                {
                    transform.position = navHit.position;
                    _agent.enabled = true;
                    _agent.Warp(navHit.position);
                }
                else
                {
                    // Knocked off a ledge/cliff into the void — kill cleanly
                    Die(Vector3.down, true);
                }
            }
        }

        private void UpdateProceduralAnimation(float dt)
        {
            if (_humanAnimator != null)
            {
                Vector3 vel = (_agent != null && _agent.enabled) ? _agent.velocity : Vector3.zero;
                _humanAnimator.Tick(dt, vel, transform.forward, _currentTarget != null);
                return;
            }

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
