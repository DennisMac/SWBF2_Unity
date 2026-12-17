using System.Collections.Generic;
using UnityEngine;
using SWBF2VR.Core;
using SWBF2VR.Loader;

namespace SWBF2VR.Conquest
{
    /// <summary>
    /// Runs an Instant Action Conquest battle on any loaded SWBF2 map:
    /// Command Post captures, 8v8 Stormtrooper vs Clone/Rebel squads, ticket bleed,
    /// player health/regeneration, and victory/defeat flow.
    /// </summary>
    public class ConquestManager : MonoBehaviour
    {
        [Header("References")]
        public VRPlayerRig PlayerRig;
        public BlasterBoltPool BoltPool;
        public VRBlasterSystem BlasterSystem;

        [Header("Match Settings")]
        public int BotsPerTeam = 8;
        public int StartingTickets = 100;
        public float BotSpawnInterval = 2.0f;

        [Header("Player Health")]
        public float MaxPlayerHealth = 100f;
        public float ShieldRegenDelay = 4.0f;
        public float ShieldRegenRate = 18f;

        public int Team1Tickets { get; private set; }
        public int Team2Tickets { get; private set; }
        public int Team1CommandPosts { get; private set; }
        public int Team2CommandPosts { get; private set; }
        public int TotalCommandPosts => _commandPosts.Count;
        public float PlayerHealth { get; private set; }
        public int PlayerKills { get; private set; }
        public string MatchStatus { get; private set; } = string.Empty;
        public CommandPostZone PlayerActiveCP { get; private set; }
        public float PlayerHitFlashAlpha { get; private set; }

        private readonly List<CommandPostZone> _commandPosts = new List<CommandPostZone>();
        private readonly List<SoldierBot> _team1Bots = new List<SoldierBot>();
        private readonly List<SoldierBot> _team2Bots = new List<SoldierBot>();
        private GameObject _conquestRoot;

        private float _spawnTimer;
        private float _bleedTimer;
        private float _lastPlayerDamageTime = -10f;
        private bool _matchOver;

        private void Awake()
        {
            PlayerHealth = MaxPlayerHealth;
        }

        public void StartMatchForWorld(LoadedWorldResult world)
        {
            ClearMatch();
            if (world == null) return;

            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (BoltPool == null) BoltPool = FindFirstObjectByType<BlasterBoltPool>();
            if (BlasterSystem == null) BlasterSystem = FindFirstObjectByType<VRBlasterSystem>();

            _conquestRoot = new GameObject("Conquest_MatchRoot");
            Team1Tickets = StartingTickets;
            Team2Tickets = StartingTickets;
            PlayerHealth = MaxPlayerHealth;
            PlayerKills = 0;
            MatchStatus = string.Empty;
            _matchOver = false;
            _spawnTimer = 1.0f;
            _bleedTimer = 2.0f;

            // Create live Command Post zones from imported map data
            var cps = world.CommandPosts;
            if (cps != null && cps.Count > 0)
            {
                for (int i = 0; i < cps.Count; i++)
                {
                    CommandPostInfo info = cps[i];
                    // Ensure both teams start with at least 1 CP so battles kick off immediately
                    int team = info.InitialTeam;
                    if (team == 0)
                    {
                        if (i == 0) team = 1;
                        else if (i == cps.Count - 1 && cps.Count > 1) team = 2;
                    }

                    var cpGo = new GameObject($"CP_{info.Name}");
                    cpGo.transform.SetParent(_conquestRoot.transform, false);
                    cpGo.transform.SetPositionAndRotation(info.Position, info.Rotation);

                    var zone = cpGo.AddComponent<CommandPostZone>();
                    zone.Initialize(info.Name, team);
                    zone.OnOwnerChanged += HandleCommandPostChanged;
                    _commandPosts.Add(zone);
                }

                // Guarantee at least one Team 1 CP and one Team 2 CP
                EnsureTeamHasCP(1);
                EnsureTeamHasCP(2);

                // Spawn VR player cleanly at a friendly Command Post
                CommandPostZone startCp = FindFirstCPForTeam(1);
                if (startCp != null && PlayerRig != null)
                {
                    PlayerRig.TeleportTo(startCp.GetSpawnPoint(), startCp.transform.rotation);
                }
            }

            RecountCommandPosts();
            Debug.Log($"[SWBF2VR] Conquest started on '{world.WorldName}': {_commandPosts.Count} Command Posts, {BotsPerTeam}v{BotsPerTeam} bots.");
        }

        private void EnsureTeamHasCP(int team)
        {
            if (FindFirstCPForTeam(team) != null || _commandPosts.Count == 0) return;

            for (int i = _commandPosts.Count - 1; i >= 0; i--)
            {
                if (_commandPosts[i].OwnerTeam == 0)
                {
                    _commandPosts[i].Initialize(_commandPosts[i].PostName, team);
                    return;
                }
            }

            if (_commandPosts.Count >= 2)
            {
                int idx = team == 1 ? 0 : _commandPosts.Count - 1;
                _commandPosts[idx].Initialize(_commandPosts[idx].PostName, team);
            }
        }

        private void Update()
        {
            if (_conquestRoot == null) return;

            float dt = Time.deltaTime;
            PruneDeadRefs(_team1Bots);
            PruneDeadRefs(_team2Bots);

            // Fade red damage vignette & regenerate player shield out of combat
            PlayerHitFlashAlpha = Mathf.Max(0f, PlayerHitFlashAlpha - dt * 2.2f);
            if (!_matchOver && PlayerHealth < MaxPlayerHealth && Time.time - _lastPlayerDamageTime >= ShieldRegenDelay)
            {
                PlayerHealth = Mathf.Min(MaxPlayerHealth, PlayerHealth + ShieldRegenRate * dt);
            }

            TickCommandPosts(dt);

            if (_matchOver) return;

            // Spawn bots up to BotsPerTeam
            _spawnTimer -= dt;
            if (_spawnTimer <= 0f)
            {
                _spawnTimer = BotSpawnInterval;
                if (_team1Bots.Count < BotsPerTeam && Team1Tickets > 0) TrySpawnBot(1);
                if (_team2Bots.Count < BotsPerTeam && Team2Tickets > 0) TrySpawnBot(2);
            }

            // Classic Battlefront ticket bleed when one team holds majority of Command Posts
            _bleedTimer -= dt;
            if (_bleedTimer <= 0f)
            {
                _bleedTimer = 2.0f;
                if (Team1CommandPosts > Team2CommandPosts) Team2Tickets = Mathf.Max(0, Team2Tickets - (Team1CommandPosts - Team2CommandPosts));
                else if (Team2CommandPosts > Team1CommandPosts) Team1Tickets = Mathf.Max(0, Team1Tickets - (Team2CommandPosts - Team1CommandPosts));
                CheckVictoryCondition();
            }
        }

        private void TickCommandPosts(float dt)
        {
            Vector3 playerPos = PlayerRig != null ? PlayerRig.transform.position : Vector3.one * 99999f;
            PlayerActiveCP = null;

            for (int i = 0; i < _commandPosts.Count; i++)
            {
                CommandPostZone cp = _commandPosts[i];
                float rSq = cp.CaptureRadius * cp.CaptureRadius;

                int t1 = 0;
                int t2 = 0;
                bool playerInside = Vector3.SqrMagnitude(playerPos - cp.transform.position) <= rSq;
                if (playerInside)
                {
                    t1++;
                    PlayerActiveCP = cp;
                }

                for (int b = 0; b < _team1Bots.Count; b++)
                {
                    if (_team1Bots[b].IsAlive && Vector3.SqrMagnitude(_team1Bots[b].transform.position - cp.transform.position) <= rSq)
                        t1++;
                }
                for (int b = 0; b < _team2Bots.Count; b++)
                {
                    if (_team2Bots[b].IsAlive && Vector3.SqrMagnitude(_team2Bots[b].transform.position - cp.transform.position) <= rSq)
                        t2++;
                }

                cp.TickCapture(dt, t1, t2, playerInside);
            }
        }

        private void TrySpawnBot(int team)
        {
            List<CommandPostZone> owned = new List<CommandPostZone>();
            for (int i = 0; i < _commandPosts.Count; i++)
            {
                if (_commandPosts[i].OwnerTeam == team) owned.Add(_commandPosts[i]);
            }
            if (owned.Count == 0) return;

            CommandPostZone cp = owned[Random.Range(0, owned.Count)];
            Vector3 spawnPos = cp.GetSpawnPoint();

            WeaponArsenalLoader arsenal = BlasterSystem != null ? BlasterSystem.Arsenal : null;
            ImportedModel soldierModel = team == 1 ? arsenal?.FriendlySoldierModel : arsenal?.EnemySoldierModel;
            WeaponDefinition weapon = null;
            if (arsenal != null && arsenal.Weapons.Count > 0)
            {
                // Team 1 uses DC-15A Clone Rifle (index 1), Team 2 uses E-11 Blaster Rifle (index 0)
                weapon = team == 1 && arsenal.Weapons.Count > 1 ? arsenal.Weapons[1] : arsenal.Weapons[0];
            }

            var botGo = new GameObject(team == 1 ? $"CloneTrooper_{_team1Bots.Count}" : $"Stormtrooper_{_team2Bots.Count}");
            botGo.transform.SetParent(_conquestRoot.transform, false);
            botGo.transform.position = spawnPos;
            botGo.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);

            var bot = botGo.AddComponent<SoldierBot>();
            bot.Initialize(this, BoltPool, team, soldierModel, weapon);

            if (team == 1) _team1Bots.Add(bot);
            else _team2Bots.Add(bot);
        }

        public Transform FindNearestVisibleEnemy(SoldierBot seeker, float maxRange)
        {
            List<SoldierBot> enemies = seeker.Team == 1 ? _team2Bots : _team1Bots;
            Vector3 eyePos = seeker.transform.position + Vector3.up * 1.55f;
            float bestDistSq = maxRange * maxRange;
            Transform bestTarget = null;

            for (int i = 0; i < enemies.Count; i++)
            {
                SoldierBot e = enemies[i];
                if (e == null || !e.IsAlive) continue;

                Vector3 targetPt = e.GetTargetAimPoint();
                float dSq = Vector3.SqrMagnitude(targetPt - eyePos);
                if (dSq < bestDistSq && HasLineOfSight(eyePos, targetPt, seeker.transform, e.transform))
                {
                    bestDistSq = dSq;
                    bestTarget = e.transform;
                }
            }

            // Team 2 (Enemy) also targets the VR player
            if (seeker.Team == 2 && PlayerRig != null && PlayerRig.PlayerCamera != null)
            {
                Vector3 playerPt = PlayerRig.PlayerCamera.transform.position - Vector3.up * 0.25f;
                float dSq = Vector3.SqrMagnitude(playerPt - eyePos);
                if (dSq < bestDistSq && HasLineOfSight(eyePos, playerPt, seeker.transform, PlayerRig.transform))
                {
                    bestTarget = PlayerRig.PlayerCamera.transform;
                }
            }

            return bestTarget;
        }

        private static bool HasLineOfSight(Vector3 from, Vector3 to, Transform ignoreSelf, Transform targetRoot)
        {
            Vector3 dir = to - from;
            float dist = dir.magnitude;
            if (dist < 0.2f) return true;

            if (Physics.Raycast(from, dir / dist, out RaycastHit hit, dist - 0.35f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.transform.IsChildOf(ignoreSelf) || hit.transform.IsChildOf(targetRoot))
                {
                    return true;
                }
                return false;
            }
            return true;
        }

        public CommandPostZone PickObjectiveForTeam(int team, Vector3 fromPos)
        {
            CommandPostZone best = null;
            float bestDistSq = float.MaxValue;

            // Prefer enemy or neutral CPs
            for (int i = 0; i < _commandPosts.Count; i++)
            {
                CommandPostZone cp = _commandPosts[i];
                if (cp.OwnerTeam == team) continue;
                float dSq = Vector3.SqrMagnitude(cp.transform.position - fromPos);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = cp;
                }
            }

            if (best == null && _commandPosts.Count > 0)
            {
                best = _commandPosts[Random.Range(0, _commandPosts.Count)];
            }
            return best;
        }

        public void DamagePlayer(float amount)
        {
            if (_matchOver) return;
            PlayerHealth -= amount;
            _lastPlayerDamageTime = Time.time;
            PlayerHitFlashAlpha = 0.65f;

            if (PlayerHealth <= 0f)
            {
                Team1Tickets = Mathf.Max(0, Team1Tickets - 1);
                PlayerHealth = MaxPlayerHealth;
                CommandPostZone cp = FindFirstCPForTeam(1);
                if (cp != null && PlayerRig != null)
                {
                    PlayerRig.TeleportTo(cp.GetSpawnPoint(), cp.transform.rotation);
                }
                else
                {
                    PlayerRig?.ResetToSpawn();
                }
                CheckVictoryCondition();
            }
        }

        public void NotifyPlayerHit(bool headshot)
        {
            WeaponArsenalLoader arsenal = BlasterSystem != null ? BlasterSystem.Arsenal : null;
            if (arsenal != null && arsenal.HitMarkerSound != null && PlayerRig != null)
            {
                BlasterBoltPool.PlayOneShot3D(PlayerRig.transform.position, arsenal.HitMarkerSound, 0.55f, 5f, 30f, headshot ? 1.35f : 1.0f);
            }
        }

        public void NotifyBotKilled(SoldierBot bot, bool killedByPlayer)
        {
            if (bot.Team == 1) Team1Tickets = Mathf.Max(0, Team1Tickets - 1);
            else if (bot.Team == 2) Team2Tickets = Mathf.Max(0, Team2Tickets - 1);

            if (killedByPlayer && bot.Team == 2)
            {
                PlayerKills++;
            }

            CheckVictoryCondition();
        }

        private void HandleCommandPostChanged(CommandPostZone cp, int oldTeam, int newTeam)
        {
            RecountCommandPosts();
            WeaponArsenalLoader arsenal = BlasterSystem != null ? BlasterSystem.Arsenal : null;
            if (arsenal != null && arsenal.CaptureSound != null && newTeam != 0)
            {
                BlasterBoltPool.PlayOneShot3D(cp.transform.position, arsenal.CaptureSound, 0.85f, 12f, 150f, newTeam == 1 ? 1.0f : 0.75f);
            }
            Debug.Log($"[SWBF2VR] Command Post '{cp.PostName}' captured by Team {newTeam}! (Blue CPs={Team1CommandPosts}, Red CPs={Team2CommandPosts})");
            CheckVictoryCondition();
        }

        private void RecountCommandPosts()
        {
            int c1 = 0, c2 = 0;
            for (int i = 0; i < _commandPosts.Count; i++)
            {
                if (_commandPosts[i].OwnerTeam == 1) c1++;
                else if (_commandPosts[i].OwnerTeam == 2) c2++;
            }
            Team1CommandPosts = c1;
            Team2CommandPosts = c2;
        }

        private void CheckVictoryCondition()
        {
            if (_matchOver) return;
            if (Team2Tickets <= 0 || (_commandPosts.Count > 0 && Team2CommandPosts == 0 && _team2Bots.Count == 0))
            {
                _matchOver = true;
                MatchStatus = "VICTORY!";
                Debug.Log("[SWBF2VR] CONQUEST VICTORY!");
            }
            else if (Team1Tickets <= 0 || (_commandPosts.Count > 0 && Team1CommandPosts == 0 && _team1Bots.Count == 0))
            {
                _matchOver = true;
                MatchStatus = "DEFEAT";
                Debug.Log("[SWBF2VR] CONQUEST DEFEAT!");
            }
        }

        private CommandPostZone FindFirstCPForTeam(int team)
        {
            for (int i = 0; i < _commandPosts.Count; i++)
            {
                if (_commandPosts[i].OwnerTeam == team) return _commandPosts[i];
            }
            return null;
        }

        private static void PruneDeadRefs(List<SoldierBot> list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] == null) list.RemoveAt(i);
            }
        }

        public void ClearMatch()
        {
            _commandPosts.Clear();
            _team1Bots.Clear();
            _team2Bots.Clear();
            PlayerActiveCP = null;
            if (_conquestRoot != null)
            {
                Destroy(_conquestRoot);
                _conquestRoot = null;
            }
        }

        private void OnDestroy()
        {
            ClearMatch();
        }
    }
}
