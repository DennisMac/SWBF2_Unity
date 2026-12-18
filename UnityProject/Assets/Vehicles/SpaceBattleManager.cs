using System.Collections.Generic;
using UnityEngine;
using SWBF2VR.Conquest;
using SWBF2VR.Core;
using SWBF2VR.Loader;

namespace SWBF2VR.Vehicles
{
    public struct SpaceLockInfo
    {
        public bool HasTarget;
        public string Label;
        public Vector3 TargetPosition;
        public Vector3 LeadPosition;
        public float Distance;
        public float HealthFraction;
        public bool IsSubsystem;
    }

    /// <summary>
    /// Orchestrates Space Battles (spa1..spa9):
    /// - Spawns era-authentic AI starfighter dogfight squadrons (X-Wing/A-Wing/Y-Wing vs TIEs,
    ///   or Jedi Starfighter/ARC-170/V-Wing vs Vulture/Tri-Fighters) patrolling & fighting between capital ships.
    /// - Activates destructible capital ship subsystems (Shield Generators, Bridge Towers, Main Engines,
    ///   Comms/Sensors, Life Support) and active exterior turbolaser turrets.
    /// - Supplies live target-lock & predictive lead calculations to the player's Starfighter cockpit HUD.
    /// </summary>
    public class SpaceBattleManager : MonoBehaviour
    {
        public VRPlayerRig PlayerRig;
        public BlasterBoltPool BoltPool;
        public VRBlasterSystem BlasterSystem;
        public ConquestManager Conquest;

        public int FightersPerTeam = 6;
        public bool IsSpaceBattleActive => _spaceRoot != null;
        public IReadOnlyList<AIStarfighter> Team1Fighters => _team1Fighters;
        public IReadOnlyList<AIStarfighter> Team2Fighters => _team2Fighters;
        public IReadOnlyList<SpaceSubsystemTarget> Subsystems => _subsystems;
        public AudioClip ExplosionClip => BlasterSystem != null && BlasterSystem.Arsenal != null ? BlasterSystem.Arsenal.ExplosionSound : null;

        private GameObject _spaceRoot;
        private readonly List<AIStarfighter> _team1Fighters = new List<AIStarfighter>();
        private readonly List<AIStarfighter> _team2Fighters = new List<AIStarfighter>();
        private readonly List<SpaceSubsystemTarget> _subsystems = new List<SpaceSubsystemTarget>();

        private SwbfEra _activeEra;
        private Vector3 _team1CarrierPos;
        private Vector3 _team2CarrierPos;
        private Vector3 _battleCenter;
        private float _battleRadius = 1500f;
        private float _respawnTimer;

        private void Awake()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            FightersPerTeam = 4;
#endif
        }

        public void StartSpaceBattle(LoadedWorldResult world, SwbfEra era)
        {
            ClearSpaceBattle();
            if (world == null || !world.IsSpaceMap) return;

            ResolveRefs();
            _activeEra = era;
            _spaceRoot = new GameObject("SWBF2_SpaceBattle");

            // Compute carrier & mid-space dogfight corridor from Command Posts / Space Targets
            ComputeCarrierPositions(world);

            // 1. Activate destructible capital ship subsystems & exterior turrets
            if (world.SpaceTargets != null)
            {
                for (int i = 0; i < world.SpaceTargets.Count; i++)
                {
                    SpaceTargetInfo info = world.SpaceTargets[i];
                    var subGo = new GameObject($"SpaceTarget_{info.Name}");
                    subGo.transform.SetParent(_spaceRoot.transform, false);
                    var sub = subGo.AddComponent<SpaceSubsystemTarget>();
                    sub.Initialize(info, this, BoltPool);
                    _subsystems.Add(sub);
                }
            }

            // 2. Launch initial AI starfighter dogfight squadrons right in the corridor between both capital ships
            for (int i = 0; i < FightersPerTeam; i++)
            {
                SpawnFighter(1, initialWave: true);
                SpawnFighter(2, initialWave: true);
            }

            _respawnTimer = 4.0f;
            Debug.Log($"[SWBF2VR] SpaceBattleManager started ({era}): {_team1Fighters.Count}v{_team2Fighters.Count} AI fighters, {_subsystems.Count} capital ship targets.");
        }

        public void ClearSpaceBattle()
        {
            _team1Fighters.Clear();
            _team2Fighters.Clear();
            _subsystems.Clear();
            if (_spaceRoot != null)
            {
                Destroy(_spaceRoot);
                _spaceRoot = null;
            }
        }

        private void Update()
        {
            if (_spaceRoot == null) return;

            PruneDeadFighters(_team1Fighters);
            PruneDeadFighters(_team2Fighters);

            _respawnTimer -= Time.deltaTime;
            if (_respawnTimer <= 0f)
            {
                _respawnTimer = 4.5f;
                if (_team1Fighters.Count < FightersPerTeam && (Conquest == null || Conquest.Team1Tickets > 0))
                {
                    SpawnFighter(1, initialWave: false);
                }
                if (_team2Fighters.Count < FightersPerTeam && (Conquest == null || Conquest.Team2Tickets > 0))
                {
                    SpawnFighter(2, initialWave: false);
                }
            }
        }

        public void FindDogfightTarget(AIStarfighter seeker, out Transform targetTf, out AIStarfighter targetFighter)
        {
            targetTf = null;
            targetFighter = null;

            List<AIStarfighter> enemies = seeker.Team == 1 ? _team2Fighters : _team1Fighters;
            float bestDistSq = 1800f * 1800f;

            for (int i = 0; i < enemies.Count; i++)
            {
                AIStarfighter e = enemies[i];
                if (e == null || !e.IsAlive) continue;
                float dSq = Vector3.SqrMagnitude(e.transform.position - seeker.transform.position);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    targetTf = e.transform;
                    targetFighter = e;
                }
            }

            // Enemy fighters actively intercept the VR player once they launch outside the hangar!
            if (seeker.Team == 2 && PlayerRig != null && PlayerRig.IsInVehicle && PlayerRig.ActiveVehicle != null)
            {
                Vector3 pPos = PlayerRig.ActiveVehicle.transform.position;
                if (Vector3.SqrMagnitude(pPos - _team1CarrierPos) > 130f * 130f)
                {
                    float dSq = Vector3.SqrMagnitude(pPos - seeker.transform.position);
                    if (dSq * 0.65f < bestDistSq)
                    {
                        targetTf = PlayerRig.ActiveVehicle.transform;
                        targetFighter = null;
                    }
                }
            }
        }

        public bool TryFindTurretTarget(Vector3 turretPos, int turretTeam, float maxRange, out Vector3 targetPos)
        {
            float maxSq = maxRange * maxRange;
            float bestSq = maxSq;
            targetPos = Vector3.zero;
            bool found = false;

            if (turretTeam == 2 && PlayerRig != null && PlayerRig.IsInVehicle && PlayerRig.ActiveVehicle != null)
            {
                Vector3 pPos = PlayerRig.ActiveVehicle.transform.position;
                float dSq = Vector3.SqrMagnitude(pPos - turretPos);
                if (dSq < bestSq)
                {
                    bestSq = dSq;
                    targetPos = pPos;
                    found = true;
                }
            }

            List<AIStarfighter> enemies = turretTeam == 1 ? _team2Fighters : _team1Fighters;
            for (int i = 0; i < enemies.Count; i++)
            {
                AIStarfighter f = enemies[i];
                if (f == null || !f.IsAlive) continue;
                float dSq = Vector3.SqrMagnitude(f.transform.position - turretPos);
                if (dSq < bestSq)
                {
                    bestSq = dSq;
                    targetPos = f.transform.position + f.Velocity * 0.45f;
                    found = true;
                }
            }
            return found;
        }

        /// <summary>
        /// Locks onto the closest enemy starfighter or enemy capital ship subsystem inside the pilot's forward cone
        /// and computes the predictive lead point for the cockpit reticle & cannon convergence.
        /// </summary>
        public SpaceLockInfo FindPilotTargetLock(Vector3 origin, Vector3 forward, float boltSpeed, float maxRange = 2800f, float maxAngleDeg = 32f)
        {
            var result = new SpaceLockInfo();
            if (!IsSpaceBattleActive) return result;

            Vector3 fwd = forward.normalized;
            float minDot = Mathf.Cos(maxAngleDeg * Mathf.Deg2Rad);
            float bestScore = float.MinValue;

            // 1. Check enemy AI starfighters
            for (int i = 0; i < _team2Fighters.Count; i++)
            {
                AIStarfighter f = _team2Fighters[i];
                if (f == null || !f.IsAlive) continue;
                Vector3 toT = f.transform.position - origin;
                float dist = toT.magnitude;
                if (dist < 15f || dist > maxRange) continue;
                float dot = Vector3.Dot(fwd, toT / dist);
                if (dot < minDot) continue;

                float score = dot * 1.4f - (dist / maxRange) * 0.55f;
                if (score > bestScore)
                {
                    bestScore = score;
                    float travelT = Mathf.Clamp(dist / Mathf.Max(60f, boltSpeed), 0f, 1.5f);
                    result = new SpaceLockInfo
                    {
                        HasTarget = true,
                        Label = f.DisplayName,
                        TargetPosition = f.transform.position,
                        LeadPosition = f.transform.position + f.Velocity * travelT,
                        Distance = dist,
                        HealthFraction = Mathf.Clamp01(f.Health / Mathf.Max(1f, f.MaxHealth)),
                        IsSubsystem = false
                    };
                }
            }

            // 2. Check enemy capital ship subsystems & turrets
            for (int i = 0; i < _subsystems.Count; i++)
            {
                SpaceSubsystemTarget s = _subsystems[i];
                if (s == null || s.IsDestroyed || s.Team != 2) continue;
                Vector3 toT = s.transform.position - origin;
                float dist = toT.magnitude;
                if (dist < 15f || dist > maxRange) continue;
                float dot = Vector3.Dot(fwd, toT / dist);
                if (dot < minDot) continue;

                float score = dot * 1.25f - (dist / maxRange) * 0.45f + (s.IsTurret ? -0.05f : 0.08f);
                if (score > bestScore)
                {
                    bestScore = score;
                    result = new SpaceLockInfo
                    {
                        HasTarget = true,
                        Label = s.DisplayLabel,
                        TargetPosition = s.transform.position,
                        LeadPosition = s.transform.position,
                        Distance = dist,
                        HealthFraction = Mathf.Clamp01(s.Health / Mathf.Max(1f, s.MaxHealth)),
                        IsSubsystem = true
                    };
                }
            }

            return result;
        }

        public void NotifyPlayerSpaceHit()
        {
            Conquest?.NotifyPlayerHit(headshot: false);
        }

        public void NotifyFighterDestroyed(AIStarfighter fighter, bool killedByPlayer)
        {
            if (Conquest != null)
            {
                Conquest.NotifySpaceObjectiveScored(fighter.Team, ticketLoss: 2, playerKill: killedByPlayer && fighter.Team == 2);
            }
        }

        public void NotifySubsystemDestroyed(SpaceSubsystemTarget sub, bool destroyedByPlayer)
        {
            if (Conquest != null)
            {
                int loss = sub.IsTurret ? 3 : 12;
                Conquest.NotifySpaceObjectiveScored(sub.Team, ticketLoss: loss, playerKill: destroyedByPlayer && sub.Team == 2);
            }
            Debug.Log($"[SWBF2VR] Space objective destroyed: {sub.DisplayLabel} (Team {sub.Team})!");
        }

        private void SpawnFighter(int team, bool initialWave)
        {
            WeaponArsenalLoader arsenal = BlasterSystem != null ? BlasterSystem.Arsenal : null;
            if (arsenal == null || arsenal.Vehicles.Count == 0) return;

            VehicleDefinition def = PickEraFighterDef(arsenal, team);
            if (def == null) return;

            Vector3 spawnPos;
            Vector3 lookTarget;
            if (initialWave)
            {
                // Spawn mid-corridor between both capital ships so space dogfights are immediately visible out the hangar!
                Vector3 laneDir = (_team2CarrierPos - _team1CarrierPos).normalized;
                float t = team == 1 ? Random.Range(0.20f, 0.48f) : Random.Range(0.52f, 0.80f);
                spawnPos = Vector3.Lerp(_team1CarrierPos, _team2CarrierPos, t) + new Vector3(
                    Random.Range(-280f, 280f),
                    Random.Range(-120f, 180f),
                    Random.Range(-280f, 280f));
                lookTarget = team == 1 ? _team2CarrierPos : _team1CarrierPos;
            }
            else
            {
                Vector3 carrier = team == 1 ? _team1CarrierPos : _team2CarrierPos;
                Vector3 towardEnemy = ((team == 1 ? _team2CarrierPos : _team1CarrierPos) - carrier).normalized;
                spawnPos = carrier + towardEnemy * 220f + new Vector3(Random.Range(-140f, 140f), Random.Range(-60f, 120f), Random.Range(-140f, 140f));
                lookTarget = _battleCenter;
            }

            Quaternion spawnRot = Quaternion.LookRotation((lookTarget - spawnPos).normalized, Vector3.up);
            var go = new GameObject($"AI_Fighter_T{team}_{def.Id}");
            go.transform.SetParent(_spaceRoot.transform, false);
            go.transform.SetPositionAndRotation(spawnPos, spawnRot);

            var fighter = go.AddComponent<AIStarfighter>();
            fighter.Initialize(this, BoltPool, def, team, _battleCenter, _battleRadius);

            if (team == 1) _team1Fighters.Add(fighter);
            else _team2Fighters.Add(fighter);
        }

        private VehicleDefinition PickEraFighterDef(WeaponArsenalLoader arsenal, int team)
        {
            string[] pool;
            if (_activeEra == SwbfEra.CloneWars)
            {
                pool = team == 1
                    ? new[] { "rep_fly_anakinstarfighter", "rep_fly_vwing", "rep_fly_arc170fighter" }
                    : new[] { "cis_fly_droidfighter", "cis_fly_tridroidfighter", "cis_fly_greviousfighter" };
            }
            else
            {
                pool = team == 1
                    ? new[] { "all_fly_xwing", "all_fly_awing", "all_fly_ywing" }
                    : new[] { "imp_fly_tiefighter", "imp_fly_tieinterceptor", "imp_fly_tiebomber" };
            }

            int pickIdx = Random.Range(0, pool.Length);
            for (int k = 0; k < pool.Length; k++)
            {
                VehicleDefinition def = arsenal.FindVehicleById(pool[(pickIdx + k) % pool.Length]);
                if (def != null) return def;
            }
            return arsenal.FindVehicleById("all_fly_xwing") ?? arsenal.FindVehicleById("imp_fly_tieinterceptor");
        }

        private void ComputeCarrierPositions(LoadedWorldResult world)
        {
            _team1CarrierPos = PlayerRig != null ? PlayerRig.transform.position : world.SuggestedSpawnPoint;
            _team2CarrierPos = _team1CarrierPos + Vector3.forward * 1600f;

            // Prefer enemy subsystem cluster center for exact enemy capital ship position
            Vector3 enemySum = Vector3.zero;
            int enemyCount = 0;
            if (world.SpaceTargets != null)
            {
                for (int i = 0; i < world.SpaceTargets.Count; i++)
                {
                    if (world.SpaceTargets[i].Team == 2)
                    {
                        enemySum += world.SpaceTargets[i].Position;
                        enemyCount++;
                    }
                }
            }

            if (enemyCount > 0)
            {
                _team2CarrierPos = enemySum / enemyCount;
            }
            else if (world.CommandPosts != null && world.CommandPosts.Count >= 2)
            {
                // Find CP furthest from Team 1 hangar
                float maxDistSq = 0f;
                for (int i = 0; i < world.CommandPosts.Count; i++)
                {
                    float dSq = Vector3.SqrMagnitude(world.CommandPosts[i].Position - _team1CarrierPos);
                    if (dSq > maxDistSq)
                    {
                        maxDistSq = dSq;
                        _team2CarrierPos = world.CommandPosts[i].Position;
                    }
                }
            }

            _battleCenter = (_team1CarrierPos + _team2CarrierPos) * 0.5f;
            float separation = Vector3.Distance(_team1CarrierPos, _team2CarrierPos);
            _battleRadius = Mathf.Clamp(separation * 0.65f, 700f, 2200f);
        }

        private static void PruneDeadFighters(List<AIStarfighter> list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] == null || !list[i].IsAlive) list.RemoveAt(i);
            }
        }

        private void ResolveRefs()
        {
            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (BoltPool == null) BoltPool = FindFirstObjectByType<BlasterBoltPool>();
            if (BlasterSystem == null) BlasterSystem = FindFirstObjectByType<VRBlasterSystem>();
            if (Conquest == null) Conquest = FindFirstObjectByType<ConquestManager>();
        }

        private void OnDestroy()
        {
            ClearSpaceBattle();
        }
    }
}
