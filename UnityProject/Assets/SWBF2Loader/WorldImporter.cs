using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using Unity.AI.Navigation;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    public struct CommandPostInfo
    {
        public string Name;
        public Vector3 Position;
        public Quaternion Rotation;
        public int InitialTeam;
    }

    public struct VehicleSpawnInfo
    {
        public string Name;
        public Vector3 Position;
        public Quaternion Rotation;
        public string ClassAllATK;
        public string ClassAllDEF;
        public string ClassImpATK;
        public string ClassImpDEF;
        public string ClassRepATK;
        public string ClassRepDEF;
        public string ClassCISATK;
        public string ClassCISDEF;
        public string ClassHisATK;
    }

    public struct SpaceTargetInfo
    {
        public string Name;
        public string DisplayLabel;
        public int Team; // 1 = Friendly (Rebels/Republic), 2 = Enemy (Empire/CIS)
        public bool IsTurret;
        public Vector3 Position;
        public Quaternion Rotation;
        public GameObject TargetObject;
    }

    public sealed class LoadedWorldResult : IDisposable
    {
        public string WorldName;
        public bool IsSpaceMap;
        public GameObject RootObject;
        public Vector3 SuggestedSpawnPoint;
        public Quaternion SuggestedSpawnRotation;
        public int InstanceCount;
        public int CollisionPrimitiveCount;
        public int SkyMeshCount;
        public List<CommandPostInfo> CommandPosts = new List<CommandPostInfo>();
        public List<VehicleSpawnInfo> VehicleSpawns = new List<VehicleSpawnInfo>();
        public List<SpaceTargetInfo> SpaceTargets = new List<SpaceTargetInfo>();
        public NavMeshSurface NavMesh;

        private readonly LvlSession _session;
        private readonly TextureImporter _textures;
        private readonly MeshImporter _meshes;
        private readonly TerrainImporter _terrain;
        private readonly SkyAndLightImporter _sky;

        public LoadedWorldResult(LvlSession session, TextureImporter textures, MeshImporter meshes, TerrainImporter terrain, SkyAndLightImporter sky)
        {
            _session = session;
            _textures = textures;
            _meshes = meshes;
            _terrain = terrain;
            _sky = sky;
        }

        public void Dispose()
        {
            if (RootObject != null)
            {
                RootObject.SetActive(false);
                if (Application.isPlaying) UnityEngine.Object.Destroy(RootObject);
                else UnityEngine.Object.DestroyImmediate(RootObject);
                RootObject = null;
            }
            _sky?.Dispose();
            _terrain?.Dispose();
            _meshes?.Dispose();
            _textures?.Dispose();
            _session?.Dispose();
        }
    }

    /// <summary>
    /// High-level loader that opens SWBF2 base + map .lvl files and constructs a navigable URP Unity scene root.
    /// </summary>
    public static class WorldImporter
    {
        public static LoadedWorldResult LoadMap(string lvlPcRoot, string mapLvlRelativePath, bool loadCollisionMeshes = true)
        {
            var session = new LvlSession(lvlPcRoot);
            var textures = new TextureImporter(session);
            var meshes = new MeshImporter(session, textures);
            var terrain = new TerrainImporter(textures);
            var sky = new SkyAndLightImporter(meshes);

            // Base shared assets + target map
            bool isSpaceMap = !string.IsNullOrEmpty(mapLvlRelativePath) &&
                              (mapLvlRelativePath.StartsWith("spa/", StringComparison.OrdinalIgnoreCase) ||
                               mapLvlRelativePath.StartsWith("spa\\", StringComparison.OrdinalIgnoreCase));

            session.QueueLvlRelative("core.lvl");
            session.QueueLvlRelative("common.lvl");
            ushort mapHandle = session.QueueLvlRelative(mapLvlRelativePath);

            // Space maps store their planet, starfield & nebula skydomes in SPA/spa_sky.lvl
            ushort spaceSkyHandle = ushort.MaxValue;
            if (isSpaceMap)
            {
                string skySub = ResolveSpaceSkySubLvl(mapLvlRelativePath);
                spaceSkyHandle = session.QueueLvlFiltered("SPA/spa_sky.lvl", new[] { skySub });
            }

            session.LoadQueuedBlocking();

            IntPtr mapLevelPtr = session.GetLevel(mapHandle);
            IntPtr spaceSkyLevelPtr = spaceSkyHandle != ushort.MaxValue ? session.GetLevel(spaceSkyHandle) : IntPtr.Zero;
            if (mapLevelPtr == IntPtr.Zero)
            {
                sky.Dispose();
                terrain.Dispose();
                meshes.Dispose();
                textures.Dispose();
                session.Dispose();
                throw new InvalidOperationException($"Failed to load SWBF2 map LVL: {mapLvlRelativePath}");
            }

            List<IntPtr> worlds = session.GetWorlds(mapLevelPtr);
            if (worlds.Count == 0)
            {
                Debug.LogWarning($"[SWBF2VR] No World chunks found inside {mapLvlRelativePath}.");
            }

            var root = new GameObject($"SWBF2_World_{mapLvlRelativePath}");
            var result = new LoadedWorldResult(session, textures, meshes, terrain, sky)
            {
                WorldName = mapLvlRelativePath,
                IsSpaceMap = isSpaceMap,
                RootObject = root,
                SuggestedSpawnPoint = new Vector3(0f, 5f, 0f),
                SuggestedSpawnRotation = Quaternion.identity
            };

            try
            {
            var primarySpawnCandidates = new List<(Vector3 pos, Quaternion rot)>();
            var secondarySpawnCandidates = new List<(Vector3 pos, Quaternion rot)>();
            var terrainBounds = new Bounds(Vector3.zero, Vector3.zero);
            bool hasTerrainBounds = false;

            // SWBF2 keeps Conquest, CTF, Hunt, and campaign posts in separate worlds inside the same .lvl.
            // The original game loads only the mode world. Mixing them stacks extra posts, including
            // design-layer zones that sit under the terrain (tat2 jawa_cp).
            string commandPostWorld = SelectCommandPostWorld(worlds, isSpaceMap);
            if (!string.IsNullOrEmpty(commandPostWorld))
            {
                Debug.Log($"[SWBF2VR] Command posts for '{mapLvlRelativePath}' come from world '{commandPostWorld}'.");
            }

            foreach (IntPtr worldPtr in worlds)
            {
                if (LibSWBF2Native.World_FetchAllFields(worldPtr, out IntPtr wNamePtr, out IntPtr skyNamePtr, out IntPtr terrPtr) == 0)
                {
                    continue;
                }

                string wName = SwbfConvert.PtrToAnsiString(wNamePtr);
                string skyName = SwbfConvert.PtrToAnsiString(skyNamePtr);

                // Skip SWBF2's baked planar water-reflection worlds (e.g., kamino1_reflections)
                if (!string.IsNullOrEmpty(wName) && wName.EndsWith("_reflections", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var layerRoot = new GameObject(string.IsNullOrEmpty(wName) ? "WorldLayer" : wName);
                layerRoot.transform.SetParent(root.transform, false);

                // 1. Terrain
                if (terrPtr != IntPtr.Zero)
                {
                    GameObject terrGo = terrain.Import(terrPtr, layerRoot.transform);
                    if (terrGo != null && terrGo.TryGetComponent<MeshRenderer>(out var mr))
                    {
                        terrainBounds = mr.bounds;
                        hasTerrainBounds = true;
                    }
                }

                // 2. World Instances (buildings, props, command posts, foliage, etc.)
                if (LibSWBF2Native.World_GetChildrenList(worldPtr, WorldChildList.Instances, out IntPtr instListPtr, out int instCount, out int instStride)
                    && instListPtr != IntPtr.Zero && instCount > 0)
                {
                    var propsParent = new GameObject("Instances");
                    propsParent.transform.SetParent(layerRoot.transform, false);

                    for (int i = 0; i < instCount; i++)
                    {
                        IntPtr instPtr = IntPtr.Add(instListPtr, i * instStride);
                        if (LibSWBF2Native.Instance_FetchSimpleFields(
                                instPtr,
                                out IntPtr iNamePtr,
                                out IntPtr rotPtr,
                                out IntPtr posPtr,
                                out IntPtr ecNamePtr,
                                out IntPtr ecPtr) == 0)
                        {
                            continue;
                        }

                        string instName = SwbfConvert.PtrToAnsiString(iNamePtr);
                        string ecName = SwbfConvert.PtrToAnsiString(ecNamePtr);
                        Vector3 pos = posPtr != IntPtr.Zero
                            ? SwbfConvert.ToUnityPos(Marshal.PtrToStructure<SwbfVec3>(posPtr))
                            : Vector3.zero;
                        Quaternion rot = rotPtr != IntPtr.Zero
                            ? SwbfConvert.ToUnityRot(Marshal.PtrToStructure<SwbfVec4>(rotPtr))
                            : Quaternion.identity;

                        // Collect Command Posts from the Conquest world only, matching the original mode load.
                        if (IsCommandPostForWorld(wName, commandPostWorld, ecName, instName, isSpaceMap))
                        {
                            primarySpawnCandidates.Add((pos, rot));

                            int team = 0;
                            string teamStr = ResolveProperty(instPtr, ecPtr, "Team");
                            if (!string.IsNullOrEmpty(teamStr) && int.TryParse(teamStr, out int parsedTeam))
                            {
                                team = Mathf.Clamp(parsedTeam, 0, 2);
                            }

                            // Avoid duplicate overlapping CP entries from multiple game-mode layers (CON/CTF/1Flag)
                            bool duplicate = false;
                            for (int cIdx = 0; cIdx < result.CommandPosts.Count; cIdx++)
                            {
                                if (Vector3.SqrMagnitude(result.CommandPosts[cIdx].Position - pos) < 36f)
                                {
                                    duplicate = true;
                                    break;
                                }
                            }
                            if (!duplicate)
                            {
                                result.CommandPosts.Add(new CommandPostInfo
                                {
                                    Name = string.IsNullOrEmpty(instName) ? $"CP_{result.CommandPosts.Count + 1}" : instName,
                                    Position = pos,
                                    Rotation = rot,
                                    InitialTeam = team
                                });
                            }
                        }
                        else if (ecName.IndexOf("vehicle_spawn", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            // Deduplicate overlapping pads across CON/CTF/1Flag world layers
                            bool dupPad = false;
                            for (int vIdx = 0; vIdx < result.VehicleSpawns.Count; vIdx++)
                            {
                                if (Vector3.SqrMagnitude(result.VehicleSpawns[vIdx].Position - pos) < 36f)
                                {
                                    dupPad = true;
                                    break;
                                }
                            }
                            if (!dupPad)
                            {
                                result.VehicleSpawns.Add(new VehicleSpawnInfo
                                {
                                    Name = string.IsNullOrEmpty(instName) ? $"VehPad_{result.VehicleSpawns.Count + 1}" : instName,
                                    Position = pos,
                                    Rotation = rot,
                                    ClassAllATK = ResolveProperty(instPtr, ecPtr, "ClassAllATK"),
                                    ClassAllDEF = ResolveProperty(instPtr, ecPtr, "ClassAllDEF"),
                                    ClassImpATK = ResolveProperty(instPtr, ecPtr, "ClassImpATK"),
                                    ClassImpDEF = ResolveProperty(instPtr, ecPtr, "ClassImpDEF"),
                                    ClassRepATK = ResolveProperty(instPtr, ecPtr, "ClassRepATK"),
                                    ClassRepDEF = ResolveProperty(instPtr, ecPtr, "ClassRepDEF"),
                                    ClassCISATK = ResolveProperty(instPtr, ecPtr, "ClassCISATK"),
                                    ClassCISDEF = ResolveProperty(instPtr, ecPtr, "ClassCISDEF"),
                                    ClassHisATK = ResolveProperty(instPtr, ecPtr, "ClassHisATK")
                                });
                            }
                        }
                        else if (ecName.IndexOf("healthrecharge", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 ecName.IndexOf("weaponrecharge", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 ecName.IndexOf("ammo", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            secondarySpawnCandidates.Add((pos, rot));
                        }

                        // On Space maps, animated capital-ship sliding doors (e.g. cis_fedcruiser_door1, spa1_prop_impdoor)
                        // default to shut without SWBF2 door scripts — keep them open so players can walk from CPs into the hangar.
                        if (isSpaceMap &&
                            ecName.IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            ecName.IndexOf("doorwaysign", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }

                        string geomName = ResolveProperty(instPtr, ecPtr, "GeometryName");

                        // Capture Space Battle exterior turrets & capital ship subsystems even when GeometryName is empty (e.g. turret spawns)
                        bool isSpaceTurret = isSpaceMap &&
                            (ecName.IndexOf("tur_bldg_spa", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             ecName.IndexOf("frigateturret", StringComparison.OrdinalIgnoreCase) >= 0);

                        if (string.IsNullOrEmpty(geomName))
                        {
                            if (isSpaceTurret)
                            {
                                TryRecordSpaceTarget(result.SpaceTargets, instName, ecName, pos, rot, targetGo: null, isTurret: true);
                            }
                            continue;
                        }

                        ImportedModel model = meshes.GetOrLoad(geomName, loadCollisionMeshes);
                        if (model == null)
                        {
                            if (isSpaceTurret)
                            {
                                TryRecordSpaceTarget(result.SpaceTargets, instName, ecName, pos, rot, targetGo: null, isTurret: true);
                            }
                            continue;
                        }

                        var go = new GameObject(string.IsNullOrEmpty(instName) ? ecName : instName);
                        go.transform.SetParent(propsParent.transform, false);
                        go.transform.SetPositionAndRotation(pos, rot);
                        go.isStatic = true;

                        var mf = go.AddComponent<MeshFilter>();
                        mf.sharedMesh = model.RenderMesh;

                        var mr = go.AddComponent<MeshRenderer>();
                        mr.sharedMaterials = model.Materials;

                        if (isSpaceMap)
                        {
                            TryRecordSpaceTarget(result.SpaceTargets, instName, ecName, pos, rot, go, isSpaceTurret);
                        }

                        // Hangar containment forcefields (e.g. imp_cap_stardestroyer_shield, cis_fedcruiser_shield_blue)
                        // must remain visually intact while allowing starfighters to fly straight out into space.
                        bool isHangarForcefield =
                            ecName.IndexOf("shield", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            ecName.IndexOf("shieldgen", StringComparison.OrdinalIgnoreCase) < 0 &&
                            ecName.IndexOf("destruct", StringComparison.OrdinalIgnoreCase) < 0;

                        if (loadCollisionMeshes && !isHangarForcefield)
                        {
                            if (model.SoldierCollisionMesh != null && model.SoldierCollisionMesh.vertexCount >= 3)
                            {
                                var mc = go.AddComponent<MeshCollider>();
                                mc.sharedMesh = model.SoldierCollisionMesh;
                            }

                            if (model.SoldierPrimitives != null && model.SoldierPrimitives.Length > 0)
                            {
                                for (int p = 0; p < model.SoldierPrimitives.Length; p++)
                                {
                                    ImportedCollisionPrimitive prim = model.SoldierPrimitives[p];
                                    var primGo = new GameObject(string.IsNullOrEmpty(prim.Name) ? $"CollPrim_{p}" : prim.Name);
                                    primGo.transform.SetParent(go.transform, false);
                                    primGo.transform.localPosition = prim.LocalPosition;
                                    primGo.transform.localRotation = prim.LocalRotation;
                                    primGo.isStatic = true;

                                    switch (prim.Type)
                                    {
                                        case ECollisionPrimitiveType.Cube:
                                        {
                                            var box = primGo.AddComponent<BoxCollider>();
                                            // SWBF2 Cube primitives store half-extents.
                                            box.size = new Vector3(
                                                Mathf.Max(0.05f, prim.Field1 * 2f),
                                                Mathf.Max(0.05f, prim.Field2 * 2f),
                                                Mathf.Max(0.05f, prim.Field3 * 2f));
                                            result.CollisionPrimitiveCount++;
                                            break;
                                        }
                                        case ECollisionPrimitiveType.Sphere:
                                        {
                                            var sph = primGo.AddComponent<SphereCollider>();
                                            sph.radius = Mathf.Max(0.05f, prim.Field1);
                                            result.CollisionPrimitiveCount++;
                                            break;
                                        }
                                        case ECollisionPrimitiveType.Cylinder:
                                        {
                                            var cap = primGo.AddComponent<CapsuleCollider>();
                                            cap.direction = 1; // Y-axis
                                            cap.radius = Mathf.Max(0.05f, prim.Field1);
                                            cap.height = Mathf.Max(cap.radius * 2f, prim.Field2 * 2f);
                                            result.CollisionPrimitiveCount++;
                                            break;
                                        }
                                    }
                                }
                            }
                        }

                        result.InstanceCount++;
                    }
                }

                // 2b. Collect spawn regions as backup spawn candidates (reliable on indoor/CTF/space maps)
                if (LibSWBF2Native.World_GetChildrenList(worldPtr, WorldChildList.Regions, out IntPtr regListPtr, out int regCount, out int regStride)
                    && regListPtr != IntPtr.Zero && regCount > 0)
                {
                    for (int r = 0; r < regCount; r++)
                    {
                        IntPtr regPtr = IntPtr.Add(regListPtr, r * regStride);
                        if (LibSWBF2Native.Region_FetchAllFields(regPtr, out _, out IntPtr rPosPtr, out IntPtr rRotPtr, out IntPtr rNamePtr, out IntPtr rTypePtr) == 0)
                        {
                            continue;
                        }

                        string rName = SwbfConvert.PtrToAnsiString(rNamePtr);
                        string rType = SwbfConvert.PtrToAnsiString(rTypePtr);
                        if (rName.IndexOf("spawn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            rType.IndexOf("spawn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            rName.IndexOf("cp", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            Vector3 rPos = rPosPtr != IntPtr.Zero
                                ? SwbfConvert.ToUnityPos(Marshal.PtrToStructure<SwbfVec3>(rPosPtr))
                                : Vector3.zero;
                            Quaternion rRot = rRotPtr != IntPtr.Zero
                                ? SwbfConvert.ToUnityRot(Marshal.PtrToStructure<SwbfVec4>(rRotPtr))
                                : Quaternion.identity;
                            secondarySpawnCandidates.Add((rPos, rRot));
                        }
                    }
                }

                // 3. Import Skydome & Map Lighting once per map
                if (!string.IsNullOrEmpty(skyName) && result.SkyMeshCount == 0)
                {
                    sky.ImportSkyAndLighting(mapLevelPtr, skyName, root.transform, isSpaceMap, spaceSkyLevelPtr);
                    result.SkyMeshCount = sky.SkyMeshCount;
                }
            }

            // Ensure space maps always configure dark space sky/no-fog even if skyName was empty
            if (isSpaceMap && result.SkyMeshCount == 0)
            {
                sky.ImportSkyAndLighting(mapLevelPtr, "space", root.transform, isSpaceMap: true, spaceSkyLevelPtr: spaceSkyLevelPtr);
                result.SkyMeshCount = sky.SkyMeshCount;
            }

            // Resolve a verified grounded spawn point (raycasting from just 1.8m above the candidate
            // so indoor maps like Death Star, Tantive IV, Hoth, and Coruscant never snap onto roofs!).
            Physics.SyncTransforms();
            if (!TryPickGroundedSpawn(primarySpawnCandidates, out Vector3 resolvedPos, out Quaternion resolvedRot) &&
                !TryPickGroundedSpawn(secondarySpawnCandidates, out resolvedPos, out resolvedRot))
            {
                Vector3 fallbackOrigin = hasTerrainBounds
                    ? new Vector3(terrainBounds.center.x, terrainBounds.max.y + 5f, terrainBounds.center.z)
                    : new Vector3(0f, 25f, 0f);

                if (Physics.Raycast(fallbackOrigin, Vector3.down, out RaycastHit fbHit, 300f, ~0, QueryTriggerInteraction.Ignore))
                {
                    resolvedPos = fbHit.point + Vector3.up * 0.25f;
                }
                else
                {
                    // Guaranteed safety platform for maps without walkable terrain under origin (e.g., outer-space maps)
                    resolvedPos = new Vector3(0f, 10f, 0f);
                    var pad = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    pad.name = "SWBF2_SafetySpawnPad";
                    pad.transform.SetParent(root.transform, false);
                    pad.transform.position = resolvedPos - new Vector3(0f, 0.5f, 0f);
                    pad.transform.localScale = new Vector3(12f, 1f, 12f);
                    Debug.LogWarning($"[SWBF2VR] No grounded spawn found in '{mapLvlRelativePath}'; created safety spawn platform.");
                }
                resolvedRot = Quaternion.identity;
            }

            result.SuggestedSpawnPoint = resolvedPos;
            result.SuggestedSpawnRotation = resolvedRot;

            // Snap each Command Post onto walkable floor and bake a runtime NavMeshSurface for AI bots
            for (int i = 0; i < result.CommandPosts.Count; i++)
            {
                CommandPostInfo cp = result.CommandPosts[i];
                if (Physics.Raycast(cp.Position + Vector3.up * 2.0f, Vector3.down, out RaycastHit cpHit, 12f, ~0, QueryTriggerInteraction.Ignore))
                {
                    cp.Position = cpHit.point;
                    result.CommandPosts[i] = cp;
                }
            }

            // Build runtime NavMesh using physics colliders (terrain + solid buildings/floors)
            var navSurface = root.AddComponent<NavMeshSurface>();
            navSurface.collectObjects = CollectObjects.Children;
            navSurface.useGeometry = UnityEngine.AI.NavMeshCollectGeometry.PhysicsColliders;
            navSurface.layerMask = ~0;
            navSurface.overrideVoxelSize = true;
            navSurface.voxelSize = 0.25f;
            navSurface.BuildNavMesh();
            result.NavMesh = navSurface;

            Debug.Log($"[SWBF2VR] Loaded '{mapLvlRelativePath}' with {result.InstanceCount} mesh instances, {result.CollisionPrimitiveCount} colliders, {result.CommandPosts.Count} Command Posts. Spawn={result.SuggestedSpawnPoint}");
            return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        private static bool TryPickGroundedSpawn(List<(Vector3 pos, Quaternion rot)> candidates, out Vector3 spawnPos, out Quaternion spawnRot)
        {
            spawnPos = Vector3.zero;
            spawnRot = Quaternion.identity;

            // Offsets around a Command Post so we stand cleanly beside any center CP pylon on solid floor
            Vector3[] lateralOffsets =
            {
                new Vector3(2.2f, 0f, 0f),
                new Vector3(-2.2f, 0f, 0f),
                new Vector3(0f, 0f, 2.2f),
                new Vector3(0f, 0f, -2.2f),
                Vector3.zero
            };

            for (int i = 0; i < candidates.Count; i++)
            {
                Vector3 basePos = candidates[i].pos;
                Quaternion rot = candidates[i].rot;

                for (int o = 0; o < lateralOffsets.Length; o++)
                {
                    Vector3 probeStart = basePos + lateralOffsets[o] + Vector3.up * 1.8f;
                    // Short downward ray (12m) from just above eye height stays below indoor ceilings!
                    if (Physics.Raycast(probeStart, Vector3.down, out RaycastHit hit, 12f, ~0, QueryTriggerInteraction.Ignore))
                    {
                        // Require a reasonably walkable floor normal (not a steep wall)
                        if (hit.normal.y < 0.55f) continue;

                        Vector3 candidateGround = hit.point + Vector3.up * 0.2f;
                        // Ensure player capsule space isn't blocked by a solid collider at chest height
                        if (!Physics.CheckSphere(candidateGround + Vector3.up * 1.0f, 0.25f, ~0, QueryTriggerInteraction.Ignore))
                        {
                            spawnPos = candidateGround;
                            spawnRot = rot;
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static void TryRecordSpaceTarget(
            List<SpaceTargetInfo> targets,
            string instName,
            string ecName,
            Vector3 pos,
            Quaternion rot,
            GameObject targetGo,
            bool isTurret)
        {
            string combined = ((instName ?? string.Empty) + " " + (ecName ?? string.Empty)).ToLowerInvariant();

            string label = null;
            if (isTurret)
            {
                label = "Ship Turret";
            }
            else if (combined.Contains("destruct") || combined.Contains("dest_tower") || combined.Contains("dest_engine") ||
                     combined.Contains("shieldgen") || combined.Contains("engine_tank") || combined.Contains("life_int"))
            {
                if (combined.Contains("shield")) label = "Shield Generator";
                else if (combined.Contains("bridge") || combined.Contains("tower")) label = "Bridge Tower";
                else if (combined.Contains("engine") || combined.Contains("eng0")) label = "Main Engines";
                else if (combined.Contains("comm") || combined.Contains("antenna")) label = "Comms Array";
                else if (combined.Contains("sensor")) label = "Sensor Array";
                else if (combined.Contains("life")) label = "Life Support";
                else label = "Ship Subsystem";
            }

            if (label == null) return;

            // Skip sensor prop spinners that overlap the exact same coordinate as the sensor relay
            for (int i = 0; i < targets.Count; i++)
            {
                if (Vector3.SqrMagnitude(targets[i].Position - pos) < 16f * 16f) return;
            }

            // Determine team ownership from instance/entity class naming (Team 1 = Rebels/Republic, Team 2 = Empire/CIS)
            int team = 0;
            if (combined.Contains("_imp") || combined.Contains("imp_") || combined.Contains("mpit") ||
                combined.Contains("_cis") || combined.Contains("cis_") || combined.Contains("ciseng") ||
                combined.Contains("cisbridge") || combined.Contains("stardestroyer") || combined.Contains("fedcruiser") ||
                combined.Contains("shield_l") || combined.Contains("shield_r") || combined.Contains("engine_l") ||
                combined.Contains("engine_c") || combined.Contains("engine_r"))
            {
                team = 2;
            }
            else if (combined.Contains("_all") || combined.Contains("all_") || combined.Contains("mpat") ||
                     combined.Contains("_rep") || combined.Contains("rep_") || combined.Contains("rebelcruiser") ||
                     combined.Contains("engine_a") || combined.Contains("assultship"))
            {
                team = 1;
            }

            if (team == 0) return;

            targets.Add(new SpaceTargetInfo
            {
                Name = string.IsNullOrEmpty(instName) ? ecName : instName,
                DisplayLabel = label,
                Team = team,
                IsTurret = isTurret,
                Position = pos,
                Rotation = rot,
                TargetObject = targetGo
            });
        }

        private static string ResolveSpaceSkySubLvl(string mapLvlRelativePath)
        {
            string lower = (mapLvlRelativePath ?? string.Empty).ToLowerInvariant();
            if (lower.Contains("spa1")) return "yav";
            if (lower.Contains("spa2")) return "cor";
            if (lower.Contains("spa3")) return "kas";
            if (lower.Contains("spa6")) return "myg";
            if (lower.Contains("spa7")) return "fel";
            if (lower.Contains("spa8")) return "hot";
            if (lower.Contains("spa9")) return "tat";
            if (lower.Contains("spa5")) return "pol";
            return "yav";
        }

        private static string SelectCommandPostWorld(List<IntPtr> worlds, bool isSpaceMap)
        {
            string bestConquest = null;
            int bestConquestCount = 0;
            string bestFallback = null;
            int bestFallbackScore = 0;

            for (int w = 0; w < worlds.Count; w++)
            {
                if (LibSWBF2Native.World_FetchAllFields(worlds[w], out IntPtr namePtr, out _, out _) == 0)
                {
                    continue;
                }

                string wName = SwbfConvert.PtrToAnsiString(namePtr);
                if (string.IsNullOrEmpty(wName) || wName.EndsWith("_reflections", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                CountCommandPosts(worlds[w], isSpaceMap, out int takeable, out int spacePosts);
                if (IsConquestWorldName(wName) && takeable > bestConquestCount)
                {
                    bestConquest = wName;
                    bestConquestCount = takeable;
                }

                int score = takeable * 10 + spacePosts;
                string lower = wName.ToLowerInvariant();
                if (lower.Contains("campaign") || lower.Contains("hunt") || lower.Contains("tdm") || lower.Contains("1flag") || lower.Contains("ctf"))
                {
                    score -= 1000;
                }
                if (lower.Contains("mp_") || lower.Contains("gameplay") || lower.Contains("obj_spawn") || lower.Contains("ass_spawn"))
                {
                    score += 3;
                }
                if (score > bestFallbackScore)
                {
                    bestFallbackScore = score;
                    bestFallback = wName;
                }
            }

            if (bestConquestCount > 0) return bestConquest;
            return bestFallbackScore > 0 ? bestFallback : null;
        }

        private static void CountCommandPosts(IntPtr worldPtr, bool isSpaceMap, out int takeable, out int spacePosts)
        {
            takeable = 0;
            spacePosts = 0;
            if (!LibSWBF2Native.World_GetChildrenList(worldPtr, WorldChildList.Instances, out IntPtr instListPtr, out int instCount, out int instStride)
                || instListPtr == IntPtr.Zero)
            {
                return;
            }

            for (int i = 0; i < instCount; i++)
            {
                IntPtr instPtr = IntPtr.Add(instListPtr, i * instStride);
                if (LibSWBF2Native.Instance_FetchSimpleFields(instPtr, out IntPtr namePtr, out _, out _, out IntPtr ecNamePtr, out _) == 0)
                {
                    continue;
                }

                string ecName = SwbfConvert.PtrToAnsiString(ecNamePtr);
                if (IsTakeableCommandPost(ecName)) takeable++;
                else if (isSpaceMap && IsSpaceCommandPost(ecName)) spacePosts++;
            }
        }

        private static bool IsCommandPostForWorld(string worldName, string commandPostWorld, string ecName, string instName, bool isSpaceMap)
        {
            if (string.IsNullOrEmpty(commandPostWorld) ||
                !string.Equals(worldName, commandPostWorld, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (IsTakeableCommandPost(ecName)) return true;
            if (!isSpaceMap) return false;

            // Space maps mark hangar posts with CTF or untakeable control zones rather than Conquest posts.
            return IsSpaceCommandPost(ecName) ||
                   ecName.IndexOf("commandpost", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   (instName.IndexOf("cp", StringComparison.OrdinalIgnoreCase) == 0 &&
                    ecName.IndexOf("vehicle_spawn", StringComparison.OrdinalIgnoreCase) < 0 &&
                    ecName.IndexOf("invisible", StringComparison.OrdinalIgnoreCase) < 0);
        }

        private static bool IsConquestWorldName(string worldName)
        {
            string n = worldName.ToLowerInvariant();
            if (n.Contains("xl")) return false;
            return n.EndsWith("_con") ||
                   n.EndsWith("_conquest") ||
                   n.EndsWith("_concp") ||
                   n.EndsWith("_cps") ||
                   n.Contains("cp-conquest") ||
                   n.Contains("cp_conquest");
        }

        private static bool IsTakeableCommandPost(string ecName)
        {
            if (string.IsNullOrEmpty(ecName)) return false;
            if (ecName.IndexOf("invisible", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (ecName.IndexOf("untakeable", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (ecName.IndexOf("controlzone_ctf", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return ecName.IndexOf("controlzone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   ecName.IndexOf("commandpost", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsSpaceCommandPost(string ecName)
        {
            if (string.IsNullOrEmpty(ecName)) return false;
            if (ecName.IndexOf("invisible", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return ecName.IndexOf("controlzone", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string ResolveProperty(IntPtr instPtr, IntPtr ecPtr, string propName)
        {
            if (instPtr != IntPtr.Zero && LibSWBF2Native.Instance_GetPropertyFromName(instPtr, propName, out IntPtr valPtr) != 0)
            {
                string val = SwbfConvert.PtrToAnsiString(valPtr);
                if (!string.IsNullOrEmpty(val)) return val;
            }

            IntPtr curEc = ecPtr;
            int depth = 0;
            while (curEc != IntPtr.Zero && depth++ < 8)
            {
                if (LibSWBF2Native.EntityClass_GetPropertyFromName(curEc, propName, out IntPtr ecValPtr) != 0)
                {
                    string val = SwbfConvert.PtrToAnsiString(ecValPtr);
                    if (!string.IsNullOrEmpty(val)) return val;
                }

                LibSWBF2Native.EntityClass_FetchAllFields(curEc, out _, out _, out IntPtr baseEc, out _);
                curEc = baseEc;
            }

            return string.Empty;
        }
    }
}
