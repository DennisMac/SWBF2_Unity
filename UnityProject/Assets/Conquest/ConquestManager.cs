using System.Collections.Generic;
using UnityEngine;
using SWBF2VR.Core;
using SWBF2VR.Loader;
using SWBF2VR.Vehicles;

namespace SWBF2VR.Conquest
{
    public enum EraSelectionMode
    {
        Auto,
        CloneWars,
        GalacticCivilWar
    }

    /// <summary>
    /// Runs an Instant Action Conquest battle on any loaded SWBF2 map:
    /// Command Post captures, era-accurate Republic vs CIS and Rebel vs Empire squads,
    /// ticket bleed, player health/regeneration, and victory/defeat flow.
    /// </summary>
    public class ConquestManager : MonoBehaviour
    {
        private static readonly HashSet<string> CloneWarsPlanets = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase)
        {
            "kam", "geo", "cor", "kas", "fel", "myg", "mus", "uta", "nab", "pol"
        };

        [Header("References")]
        public VRPlayerRig PlayerRig;
        public BlasterBoltPool BoltPool;
        public VRBlasterSystem BlasterSystem;
        public VehicleManager Vehicles;
        public SpaceBattleManager SpaceBattle;

        [Header("Match Settings")]
        public int BotsPerTeam = 8;
        public int StartingTickets = 100;
        public float BotSpawnInterval = 2.0f;
        public EraSelectionMode EraMode = EraSelectionMode.Auto;

        [Header("Player Health")]
        public float MaxPlayerHealth = 100f;
        public float ShieldRegenDelay = 4.0f;
        public float ShieldRegenRate = 18f;

        public SwbfEra ActiveEra { get; private set; } = SwbfEra.GalacticCivilWar;
        public SwbfFaction Team1Faction { get; private set; } = SwbfFaction.Rebels;
        public SwbfFaction Team2Faction { get; private set; } = SwbfFaction.Empire;
        public string Team1ShortName => Team1Faction == SwbfFaction.Republic ? "REP" : "REB";
        public string Team2ShortName => Team2Faction == SwbfFaction.CIS ? "CIS" : "IMP";
        public string EraDisplayLabel
        {
            get
            {
                string activeTag = ActiveEra == SwbfEra.CloneWars ? "CW" : "GCW";
                return EraMode switch
                {
                    EraSelectionMode.CloneWars => "Era: Clone Wars",
                    EraSelectionMode.GalacticCivilWar => "Era: Civil War",
                    _ => $"Era: Auto ({activeTag})"
                };
            }
        }

        public int Team1Tickets { get; private set; }
        public int Team2Tickets { get; private set; }
        public int Team1CommandPosts { get; private set; }
        public int Team2CommandPosts { get; private set; }
        public int TotalCommandPosts => _commandPosts.Count;
        public IReadOnlyList<CommandPostZone> CommandPosts => _commandPosts;
        public IReadOnlyList<SoldierBot> Team1Bots => _team1Bots;
        public IReadOnlyList<SoldierBot> Team2Bots => _team2Bots;
        public bool IsSpaceBattle => _activeWorld != null && _activeWorld.IsSpaceMap;
        public float PlayerHealth { get; private set; }
        public int PlayerKills { get; private set; }
        public string MatchStatus { get; private set; } = string.Empty;
        public CommandPostZone PlayerActiveCP { get; private set; }
        public float PlayerHitFlashAlpha { get; private set; }

        private readonly List<CommandPostZone> _commandPosts = new List<CommandPostZone>();
        private readonly List<SoldierBot> _team1Bots = new List<SoldierBot>();
        private readonly List<SoldierBot> _team2Bots = new List<SoldierBot>();
        private GameObject _conquestRoot;
        private LoadedWorldResult _activeWorld;

        private float _spawnTimer;
        private float _bleedTimer;
        private float _lastPlayerDamageTime = -10f;
        private bool _matchOver;

        private void Awake()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Smooth standalone Meta Quest default (still adjustable 4v4 / 8v8 / 12v12 in the VR Menu)
            BotsPerTeam = Mathf.Min(BotsPerTeam, 6);
#endif
            PlayerHealth = MaxPlayerHealth;
        }

        public void StartMatchForWorld(LoadedWorldResult world)
        {
            ClearMatch();
            _activeWorld = world;
            if (world == null) return;

            if (PlayerRig == null) PlayerRig = FindFirstObjectByType<VRPlayerRig>();
            if (BoltPool == null) BoltPool = FindFirstObjectByType<BlasterBoltPool>();
            if (BlasterSystem == null) BlasterSystem = FindFirstObjectByType<VRBlasterSystem>();
            if (Vehicles == null) Vehicles = FindFirstObjectByType<VehicleManager>();
            if (SpaceBattle == null) SpaceBattle = FindFirstObjectByType<SpaceBattleManager>();

            ResolveActiveEra(world.WorldName);
            BlasterSystem?.EquipDefaultWeaponForFaction(Team1Faction);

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
                    zone.Initialize(info.Name, team, BlasterSystem != null ? BlasterSystem.Arsenal : null, Team1Faction, Team2Faction);
                    zone.OnOwnerChanged += HandleCommandPostChanged;
                    _commandPosts.Add(zone);
                }

                // Guarantee at least one Team 1 CP and one Team 2 CP
                EnsureTeamHasCP(1);
                EnsureTeamHasCP(2);

                // Place an FX-7 Medical Droid and a GNK Weapon Gonk Droid beside every Command Post
                SpawnSupportDroidsAtCommandPosts();

                // Spawn VR player cleanly at a verified grounded friendly Command Post
                // (or keep WorldImporter's verified SuggestedSpawnPoint if no CP has solid floor)
                CommandPostZone startCp = FindFirstCPForTeam(1);
                if (startCp != null && PlayerRig != null && startCp.TryGetGroundedSpawnPoint(out Vector3 cpSpawn))
                {
                    PlayerRig.TeleportTo(cpSpawn, startCp.transform.rotation);
                }
            }

            RecountCommandPosts();
            Vehicles?.SpawnVehiclesForWorld(world, ActiveEra);
            if (world.IsSpaceMap)
            {
                SpaceBattle?.StartSpaceBattle(world, ActiveEra);
            }
            Debug.Log($"[SWBF2VR] Conquest started on '{world.WorldName}' ({ActiveEra}: {Team1Faction} vs {Team2Faction}): {_commandPosts.Count} Command Posts, {BotsPerTeam}v{BotsPerTeam} bots.");
        }

        private void ResolveActiveEra(string worldName)
        {
            if (EraMode == EraSelectionMode.CloneWars)
            {
                ActiveEra = SwbfEra.CloneWars;
            }
            else if (EraMode == EraSelectionMode.GalacticCivilWar)
            {
                ActiveEra = SwbfEra.GalacticCivilWar;
            }
            else
            {
                string planet = string.Empty;
                if (!string.IsNullOrWhiteSpace(worldName))
                {
                    string norm = worldName.Replace('\\', '/');
                    int slash = norm.IndexOf('/');
                    planet = slash > 0 ? norm.Substring(0, slash) : norm.Substring(0, Mathf.Min(3, norm.Length));
                }
                ActiveEra = CloneWarsPlanets.Contains(planet) ? SwbfEra.CloneWars : SwbfEra.GalacticCivilWar;
            }

            if (ActiveEra == SwbfEra.CloneWars)
            {
                Team1Faction = SwbfFaction.Republic;
                Team2Faction = SwbfFaction.CIS;
            }
            else
            {
                Team1Faction = SwbfFaction.Rebels;
                Team2Faction = SwbfFaction.Empire;
            }
        }

        public void CycleEraMode()
        {
            EraMode = EraMode switch
            {
                EraSelectionMode.Auto => EraSelectionMode.CloneWars,
                EraSelectionMode.CloneWars => EraSelectionMode.GalacticCivilWar,
                _ => EraSelectionMode.Auto
            };
            Debug.Log($"[SWBF2VR] Era mode switched to {EraMode}. Restarting match with new factions.");
            RestartMatch();
        }

        private void EnsureTeamHasCP(int team)
        {
            if (FindFirstCPForTeam(team) != null || _commandPosts.Count == 0) return;

            for (int i = _commandPosts.Count - 1; i >= 0; i--)
            {
                if (_commandPosts[i].OwnerTeam == 0)
                {
                    _commandPosts[i].SetOwnerTeam(team);
                    return;
                }
            }

            if (_commandPosts.Count >= 2)
            {
                int idx = team == 1 ? 0 : _commandPosts.Count - 1;
                _commandPosts[idx].SetOwnerTeam(team);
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

        public void RestartMatch()
        {
            if (_activeWorld != null)
            {
                StartMatchForWorld(_activeWorld);
            }
        }

        public void CycleSquadSize()
        {
            if (BotsPerTeam <= 4) BotsPerTeam = 8;
            else if (BotsPerTeam <= 8) BotsPerTeam = 12;
            else BotsPerTeam = 4;
            Debug.Log($"[SWBF2VR] Squad size set to {BotsPerTeam}v{BotsPerTeam}.");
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

            // Pick squad class mix: ~60% Assault, ~20% Scout Sniper, ~20% Heavy Rocket Trooper
            float roll = Random.value;
            BotClass role = roll < 0.60f ? BotClass.Assault : (roll < 0.80f ? BotClass.Sniper : BotClass.Heavy);

            WeaponArsenalLoader arsenal = BlasterSystem != null ? BlasterSystem.Arsenal : null;
            SwbfFaction faction = team == 1 ? Team1Faction : Team2Faction;
            FactionLoadout loadout = arsenal?.GetFactionLoadout(faction);

            ImportedModel soldierModel = null;
            WeaponDefinition weapon = null;
            bool isDroid = loadout != null && loadout.IsDroid;

            if (loadout != null)
            {
                if (role == BotClass.Sniper)
                {
                    soldierModel = loadout.SniperModel ?? loadout.AssaultModel;
                    weapon = loadout.SniperWeapon ?? loadout.AssaultWeapon;
                }
                else if (role == BotClass.Heavy)
                {
                    soldierModel = loadout.HeavyModel ?? loadout.AssaultModel;
                    weapon = loadout.HeavyWeapon ?? loadout.AssaultWeapon;
                }
                else
                {
                    soldierModel = loadout.AssaultModel;
                    weapon = loadout.AssaultWeapon;
                }
            }
            else if (arsenal != null)
            {
                soldierModel = role == BotClass.Sniper
                    ? (team == 1 ? arsenal.FriendlySniperModel : arsenal.EnemySniperModel)
                    : (team == 1 ? arsenal.FriendlySoldierModel : arsenal.EnemySoldierModel);
                if (arsenal.Weapons.Count > 0)
                {
                    weapon = team == 1 && arsenal.Weapons.Count > 1 ? arsenal.Weapons[1] : arsenal.Weapons[0];
                }
            }

            string prefix = loadout != null ? loadout.ShortName : (team == 1 ? "Team1" : "Team2");
            var botGo = new GameObject($"{prefix}_{role}_{(team == 1 ? _team1Bots.Count : _team2Bots.Count)}");
            botGo.transform.SetParent(_conquestRoot.transform, false);
            botGo.transform.position = spawnPos;
            botGo.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);

            var bot = botGo.AddComponent<SoldierBot>();
            bot.Initialize(this, BoltPool, team, role, soldierModel, weapon, arsenal?.HumanAnimations, isDroid, arsenal?.DroidHitSounds);

            if (team == 1) _team1Bots.Add(bot);
            else _team2Bots.Add(bot);
        }

        public bool TryFindEnemyInCone(Vector3 origin, Vector3 forward, float maxRange, float maxAngleDeg, out Vector3 aimPoint)
        {
            aimPoint = Vector3.zero;
            float minDot = Mathf.Cos(maxAngleDeg * Mathf.Deg2Rad);
            float bestScore = float.MinValue;
            bool found = false;

            for (int i = 0; i < _team2Bots.Count; i++)
            {
                SoldierBot b = _team2Bots[i];
                if (b == null || !b.IsAlive) continue;

                Vector3 pt = b.GetTargetAimPoint();
                Vector3 toBot = pt - origin;
                float dist = toBot.magnitude;
                if (dist < 1f || dist > maxRange) continue;

                float dot = Vector3.Dot(forward, toBot / dist);
                if (dot >= minDot)
                {
                    float score = dot - dist * 0.002f;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        aimPoint = pt;
                        found = true;
                    }
                }
            }
            return found;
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

            // Team 2 also engages the VR player when they are the closest visible target, including inside a vehicle.
            if (seeker.Team == 2 && PlayerRig != null && PlayerRig.PlayerCamera != null)
            {
                Vector3 playerPt = PlayerRig.PlayerCamera.transform.position - Vector3.up * 0.22f;
                float dSq = Vector3.SqrMagnitude(playerPt - eyePos);
                Transform vehicleRoot = PlayerRig.IsInVehicle && PlayerRig.ActiveVehicle != null
                    ? PlayerRig.ActiveVehicle.transform
                    : null;
                if (dSq < bestDistSq
                    && HasLineOfSight(eyePos, playerPt, seeker.transform, PlayerRig.transform, vehicleRoot))
                {
                    bestTarget = PlayerRig.PlayerCamera.transform;
                }
            }

            return bestTarget;
        }

        private static bool HasLineOfSight(Vector3 from, Vector3 to, Transform ignoreSelf, Transform targetRoot, Transform extraTargetRoot = null)
        {
            Vector3 dir = to - from;
            float dist = dir.magnitude;
            if (dist < 0.2f) return true;

            if (Physics.Raycast(from, dir / dist, out RaycastHit hit, dist - 0.35f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.transform.IsChildOf(ignoreSelf)
                    || hit.transform.IsChildOf(targetRoot)
                    || (extraTargetRoot != null && hit.transform.IsChildOf(extraTargetRoot)))
                {
                    return true;
                }
                return false;
            }
            return true;
        }

        public CommandPostZone PickObjectiveForTeam(int team, Vector3 fromPos, SoldierBot seeker)
        {
            List<SoldierBot> mates = team == 1 ? _team1Bots : _team2Bots;
            CommandPostZone best = null;
            float bestScore = float.MaxValue;

            for (int i = 0; i < _commandPosts.Count; i++)
            {
                CommandPostZone cp = _commandPosts[i];
                if (cp == null) continue;

                int crowd = 0;
                for (int m = 0; m < mates.Count; m++)
                {
                    SoldierBot mate = mates[m];
                    if (mate == null || mate == seeker || !mate.IsAlive) continue;
                    if (mate.ObjectiveCP == cp) crowd++;
                }

                float dist = Vector3.Distance(cp.transform.position, fromPos);
                // Crowd cost keeps a squad from collapsing onto one post. Unowned posts stay slightly preferred.
                float score = dist + crowd * 42f;
                if (cp.OwnerTeam == team) score += 22f;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = cp;
                }
            }

            return best;
        }

        public void HealPlayer(float amount)
        {
            if (_matchOver || amount <= 0f) return;
            PlayerHealth = Mathf.Min(MaxPlayerHealth, PlayerHealth + amount);
        }

        public void DamagePlayer(float amount)
        {
            if (_matchOver) return;
            // Vehicle hull absorbs incoming fire while the player is piloting inside a cockpit
            if (PlayerRig != null && PlayerRig.IsInVehicle && PlayerRig.ActiveVehicle != null)
            {
                PlayerRig.ActiveVehicle.ApplyDamage(amount, PlayerRig.ActiveVehicle.transform.position, attackerTeam: 2);
                return;
            }
            PlayerHealth -= amount;
            _lastPlayerDamageTime = Time.time;
            PlayerHitFlashAlpha = 0.65f;

            if (PlayerHealth <= 0f)
            {
                Team1Tickets = Mathf.Max(0, Team1Tickets - 1);
                PlayerHealth = MaxPlayerHealth;
                CommandPostZone cp = FindFirstCPForTeam(1);
                if (cp != null && PlayerRig != null && cp.TryGetGroundedSpawnPoint(out Vector3 cpSpawn))
                {
                    PlayerRig.TeleportTo(cpSpawn, cp.transform.rotation);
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

        public void NotifySpaceObjectiveScored(int damagedTeam, int ticketLoss, bool playerKill)
        {
            if (damagedTeam == 1) Team1Tickets = Mathf.Max(0, Team1Tickets - ticketLoss);
            else if (damagedTeam == 2) Team2Tickets = Mathf.Max(0, Team2Tickets - ticketLoss);

            if (playerKill)
            {
                PlayerKills++;
            }

            if (ticketLoss >= 10 && PlayerRig != null)
            {
                WeaponArsenalLoader arsenal = BlasterSystem != null ? BlasterSystem.Arsenal : null;
                AudioClip chime = damagedTeam == 2 ? arsenal?.CaptureSound : arsenal?.LostSound;
                if (chime != null)
                {
                    BlasterBoltPool.PlayOneShot3D(PlayerRig.transform.position, chime, 0.75f, 4f, 40f);
                }
            }

            CheckVictoryCondition();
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
            if (arsenal != null && newTeam != 0)
            {
                AudioClip cpClip = newTeam == 1 ? arsenal.CaptureSound : (arsenal.LostSound ?? arsenal.CaptureSound);
                if (cpClip != null)
                {
                    BlasterBoltPool.PlayOneShot3D(cp.transform.position, cpClip, 0.85f, 12f, 150f, 1.0f);
                }
            }
            Debug.Log($"[SWBF2VR] Command Post '{cp.PostName}' captured by {(newTeam == 1 ? Team1ShortName : Team2ShortName)}! ({Team1ShortName} CPs={Team1CommandPosts}, {Team2ShortName} CPs={Team2CommandPosts})");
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

        private void SpawnSupportDroidsAtCommandPosts()
        {
            WeaponArsenalLoader arsenal = BlasterSystem != null ? BlasterSystem.Arsenal : null;
            int placed = 0;

            for (int i = 0; i < _commandPosts.Count; i++)
            {
                CommandPostZone cp = _commandPosts[i];
                if (cp == null) continue;

                Vector3 cpPos = cp.transform.position;
                Vector3 right = cp.transform.right;
                Vector3 fwd = cp.transform.forward;

                if (TryFindDroidSpot(cpPos, new[] { right * 6.8f, -right * 6.8f, fwd * 6.8f, -fwd * 6.8f }, out Vector3 medPos))
                {
                    Vector3 lookMed = cpPos - medPos;
                    lookMed.y = 0f;
                    Quaternion medRot = lookMed.sqrMagnitude > 0.01f ? Quaternion.LookRotation(lookMed.normalized, Vector3.up) : cp.transform.rotation;
                    CreateSupportDroid($"MedDroid_{cp.PostName}", SupportDroidType.Medical, medPos, medRot, arsenal, cp);
                    placed++;
                }

                if (TryFindDroidSpot(cpPos, new[] { -right * 6.8f, -fwd * 6.8f, right * 6.8f + fwd * 3.5f, fwd * 6.8f }, out Vector3 ammoPos))
                {
                    Vector3 lookAmmo = cpPos - ammoPos;
                    lookAmmo.y = 0f;
                    Quaternion ammoRot = lookAmmo.sqrMagnitude > 0.01f ? Quaternion.LookRotation(lookAmmo.normalized, Vector3.up) : cp.transform.rotation;
                    CreateSupportDroid($"GonkDroid_{cp.PostName}", SupportDroidType.Ammo, ammoPos, ammoRot, arsenal, cp);
                    placed++;
                }
            }

            if (placed > 0)
            {
                Debug.Log($"[SWBF2VR] Spawned {placed} Medical & Weapon Gonk droids across {_commandPosts.Count} Command Posts.");
            }
        }

        private void CreateSupportDroid(string name, SupportDroidType type, Vector3 pos, Quaternion rot, WeaponArsenalLoader arsenal, CommandPostZone ownerCP)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_conquestRoot.transform, false);
            go.transform.SetPositionAndRotation(pos, rot);
            var droid = go.AddComponent<SupportDroidStation>();
            droid.Initialize(type, arsenal, this, PlayerRig, BlasterSystem, ownerCP);
        }

        private static bool TryFindDroidSpot(Vector3 cpPos, Vector3[] offsets, out Vector3 groundedPos)
        {
            for (int i = 0; i < offsets.Length; i++)
            {
                Vector3 cand = cpPos + offsets[i];
                // Raycast from just 2.2m above the CP so indoor maps (Death Star, Tantive IV, Space Hangars) stay on the floor
                if (Physics.Raycast(cand + Vector3.up * 2.2f, Vector3.down, out RaycastHit hit, 8f, ~0, QueryTriggerInteraction.Ignore)
                    && hit.normal.y > 0.65f
                    && Mathf.Abs(hit.point.y - cpPos.y) <= 2.5f)
                {
                    groundedPos = hit.point;
                    return true;
                }
            }

            if (Physics.Raycast(cpPos + Vector3.up * 2.2f, Vector3.down, out RaycastHit fallbackHit, 8f, ~0, QueryTriggerInteraction.Ignore))
            {
                groundedPos = fallbackHit.point + offsets[0] * 0.65f;
                return true;
            }

            groundedPos = cpPos + offsets[0];
            return true;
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
            SpaceBattle?.ClearSpaceBattle();
            Vehicles?.ClearVehicles();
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
