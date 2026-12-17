using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    public sealed class WeaponDefinition
    {
        public string DisplayName;
        public string EntityClassName;
        public ImportedModel Model;
        public Vector3 ModelRotationOffsetEuler;
        public Vector3 ModelPositionOffset;
        public Vector3 MuzzleLocalPosition;
        public Color BoltColor;
        public float BoltSpeed;
        public float BoltLength;
        public float BoltRadius;
        public float ShotDelay;
        public int ClipSize;
        public float ReloadTime;
        public float SpreadDegrees;
        public bool IsAutomatic;
        public bool IsExplosive;
        public bool SupportsTwoHandGrip;
        public AudioClip FireSound;
    }

    /// <summary>
    /// Loads a lightweight persistent SWBF2 side-weapon session once at startup so switching maps
    /// does not reload player blasters, models, or weapon audio.
    /// </summary>
    public sealed class WeaponArsenalLoader : IDisposable
    {
        public List<WeaponDefinition> Weapons { get; } = new List<WeaponDefinition>();
        public ImportedModel GrenadeModel { get; private set; }
        public ImportedModel FriendlySoldierModel { get; private set; }
        public ImportedModel EnemySoldierModel { get; private set; }
        public AudioClip ExplosionSound { get; private set; }
        public AudioClip ReloadSound { get; private set; }
        public AudioClip SwitchSound { get; private set; }
        public AudioClip HitMarkerSound { get; private set; }
        public AudioClip CaptureSound { get; private set; }

        private LvlSession _session;
        private TextureImporter _textures;
        private MeshImporter _meshes;
        private SoundImporter _sounds;

        public void Load(string lvlPcRoot)
        {
            Dispose();

            _session = new LvlSession(lvlPcRoot);
            _textures = new TextureImporter(_session);
            _meshes = new MeshImporter(_session, _textures);
            _sounds = new SoundImporter();

            ushort commonHandle = _session.QueueLvlRelative("common.lvl");
            _session.QueueLvlFiltered("side/imp.lvl", new[]
            {
                "imp_inf_rifleman_desert",
                "imp_inf_sniper",
                "imp_inf_rocketeer",
                "imp_inf_officer"
            });
            _session.QueueLvlFiltered("side/rep.lvl", new[]
            {
                "rep_inf_ep3_rifleman",
                "rep_inf_ep3_sniper"
            });

            _session.LoadQueuedBlocking();

            // Try extracting any bundled sounds from common.lvl, plus create reliable sci-fi fallbacks
            IntPtr commonLvl = _session.GetLevel(commonHandle);
            _sounds.LoadSoundsFromLevel(commonLvl);

            AudioClip rifleSfx = _sounds.CreateProceduralBlasterClip("SFX_E11", 1550f, 190f, 0.16f, 0.35f);
            AudioClip cloneSfx = _sounds.CreateProceduralBlasterClip("SFX_DC15", 1900f, 240f, 0.14f, 0.28f);
            AudioClip pistolSfx = _sounds.CreateProceduralBlasterClip("SFX_Pistol", 2200f, 340f, 0.12f, 0.22f);
            AudioClip sniperSfx = _sounds.CreateProceduralBlasterClip("SFX_Sniper", 2600f, 120f, 0.28f, 0.45f);
            AudioClip rocketSfx = _sounds.CreateProceduralBlasterClip("SFX_Rocket", 420f, 85f, 0.42f, 0.72f);
            ExplosionSound = _sounds.CreateProceduralExplosionClip("SFX_Explosion", 0.85f);
            ReloadSound = _sounds.CreateProceduralBlasterClip("SFX_Reload", 420f, 920f, 0.18f, 0.10f);
            SwitchSound = _sounds.CreateProceduralBlasterClip("SFX_Switch", 620f, 880f, 0.08f, 0.05f);
            HitMarkerSound = _sounds.CreateProceduralBlasterClip("SFX_HitMarker", 1400f, 950f, 0.06f, 0.12f);
            CaptureSound = _sounds.CreateProceduralBlasterClip("SFX_Capture", 520f, 1040f, 0.45f, 0.04f);

            TryAddWeapon("E-11 Blaster Rifle", "imp_weap_inf_rifle", new[] { "imp_weap_inf_rifle", "imp_1st_weap_inf_rifle" },
                new Color(1.0f, 0.14f, 0.10f), boltSpeed: 115f, boltLen: 2.2f, boltRad: 0.028f,
                defaultDelay: 0.15f, defaultClip: 40, reloadTime: 1.4f, spread: 1.2f,
                auto: true, explosive: false, twoHand: true, fireSfx: rifleSfx);

            TryAddWeapon("DC-15A Clone Rifle", "rep_weap_inf_rifle", new[] { "rep_weap_inf_rifle", "rep_1st_weap_inf_rifle" },
                new Color(0.18f, 0.58f, 1.0f), boltSpeed: 125f, boltLen: 2.4f, boltRad: 0.028f,
                defaultDelay: 0.13f, defaultClip: 50, reloadTime: 1.5f, spread: 1.0f,
                auto: true, explosive: false, twoHand: true, fireSfx: cloneSfx);

            TryAddWeapon("Imperial Blaster Pistol", "imp_weap_inf_pistol", new[] { "imp_weap_inf_pistol", "imp_1st_weap_inf_pistol" },
                new Color(1.0f, 0.22f, 0.12f), boltSpeed: 105f, boltLen: 1.6f, boltRad: 0.022f,
                defaultDelay: 0.20f, defaultClip: 24, reloadTime: 1.0f, spread: 0.9f,
                auto: false, explosive: false, twoHand: false, fireSfx: pistolSfx);

            TryAddWeapon("Imperial Sniper Rifle", "imp_weap_inf_sniper", new[] { "imp_weap_inf_sniperrifle", "rep_weap_inf_sniperrifle" },
                new Color(1.0f, 0.82f, 0.22f), boltSpeed: 220f, boltLen: 4.5f, boltRad: 0.022f,
                defaultDelay: 0.85f, defaultClip: 6, reloadTime: 1.8f, spread: 0.15f,
                auto: false, explosive: false, twoHand: true, fireSfx: sniperSfx);

            TryAddWeapon("PLX-1 Rocket Launcher", "imp_weap_inf_rocket_launcher", new[] { "imp_weap_inf_launcher", "imp_1st_weap_inf_launcher" },
                new Color(1.0f, 0.52f, 0.10f), boltSpeed: 42f, boltLen: 0.85f, boltRad: 0.08f,
                defaultDelay: 1.35f, defaultClip: 4, reloadTime: 2.2f, spread: 0.35f,
                auto: false, explosive: true, twoHand: true, fireSfx: rocketSfx);

            GrenadeModel = TryLoadFirstModel(new[]
            {
                "com_weap_inf_grenadethermal_ord",
                "com_weap_inf_thermaldetonator_ord",
                "imp_weap_inf_thermaldetonator"
            });

            FriendlySoldierModel = TryLoadFirstModel(new[]
            {
                "rep_inf_ep3trooper",
                "rep_inf_ep3sniper"
            });
            EnemySoldierModel = TryLoadFirstModel(new[]
            {
                "imp_inf_shocktrooper",
                "imp_inf_scout"
            });

            Debug.Log($"[SWBF2VR] WeaponArsenalLoader ready: {Weapons.Count} weapons, FriendlySoldier={(FriendlySoldierModel != null ? FriendlySoldierModel.Name : "Fallback")}, EnemySoldier={(EnemySoldierModel != null ? EnemySoldierModel.Name : "Fallback")}.");
        }

        private void TryAddWeapon(
            string displayName,
            string entityClassName,
            string[] fallbackModelNames,
            Color boltColor,
            float boltSpeed,
            float boltLen,
            float boltRad,
            float defaultDelay,
            int defaultClip,
            float reloadTime,
            float spread,
            bool auto,
            bool explosive,
            bool twoHand,
            AudioClip fireSfx)
        {
            IntPtr ecPtr = _session.FindEntityClass(entityClassName);
            string geomName = GetEcProperty(ecPtr, "GeometryName");

            ImportedModel model = null;
            if (!string.IsNullOrEmpty(geomName))
            {
                model = _meshes.GetOrLoad(geomName, includeCollision: false);
            }
            if (model == null)
            {
                model = TryLoadFirstModel(fallbackModelNames);
            }

            float shotDelay = ParseFloatProp(ecPtr, "ShotDelay", defaultDelay);
            int clipSize = Mathf.Clamp(ParseIntProp(ecPtr, "ClipSize", defaultClip), 2, 120);
            float reload = Mathf.Clamp(ParseFloatProp(ecPtr, "ReloadTime", reloadTime), 0.6f, 3.0f);

            // Detect weapon barrel orientation from mesh bounds so the barrel always aims along +Z in Unity VR hand space
            Vector3 rotEuler = Vector3.zero;
            Vector3 posOffset = Vector3.zero;
            Vector3 muzzleLocal = new Vector3(0f, 0.04f, 0.45f);

            if (model != null && model.RenderMesh != null)
            {
                Bounds b = model.RenderMesh.bounds;
                Vector3 sz = b.size;
                // SWBF2 weapon meshes are typically oriented along +Z (forward) or +X (sideways).
                if (sz.x > sz.z * 1.35f && sz.x >= sz.y)
                {
                    rotEuler = new Vector3(0f, -90f, 0f);
                    float barrelHalf = sz.x * 0.5f;
                    muzzleLocal = new Vector3(0f, b.center.y, barrelHalf + 0.04f);
                    posOffset = new Vector3(0f, -0.02f, barrelHalf * 0.35f);
                }
                else
                {
                    // Already aligned along Z; shift grip slightly forward so stock sits cleanly against hand
                    float barrelLen = Mathf.Max(0.25f, b.max.z);
                    muzzleLocal = new Vector3(b.center.x, b.center.y + 0.02f, barrelLen + 0.04f);
                    posOffset = new Vector3(-b.center.x, -b.min.y * 0.35f, 0.05f);
                }
            }

            Weapons.Add(new WeaponDefinition
            {
                DisplayName = displayName,
                EntityClassName = entityClassName,
                Model = model,
                ModelRotationOffsetEuler = rotEuler,
                ModelPositionOffset = posOffset,
                MuzzleLocalPosition = muzzleLocal,
                BoltColor = boltColor,
                BoltSpeed = boltSpeed,
                BoltLength = boltLen,
                BoltRadius = boltRad,
                ShotDelay = Mathf.Clamp(shotDelay, 0.08f, 2.0f),
                ClipSize = clipSize,
                ReloadTime = reload,
                SpreadDegrees = spread,
                IsAutomatic = auto,
                IsExplosive = explosive,
                SupportsTwoHandGrip = twoHand,
                FireSound = fireSfx
            });
        }

        private ImportedModel TryLoadFirstModel(string[] names)
        {
            if (names == null) return null;
            for (int i = 0; i < names.Length; i++)
            {
                ImportedModel m = _meshes.GetOrLoad(names[i], includeCollision: false);
                if (m != null) return m;
            }
            return null;
        }

        private static string GetEcProperty(IntPtr ecPtr, string propName)
        {
            IntPtr cur = ecPtr;
            int depth = 0;
            while (cur != IntPtr.Zero && depth++ < 6)
            {
                if (LibSWBF2Native.EntityClass_GetPropertyFromName(cur, propName, out IntPtr valPtr) != 0)
                {
                    string v = SwbfConvert.PtrToAnsiString(valPtr);
                    if (!string.IsNullOrEmpty(v)) return v;
                }
                LibSWBF2Native.EntityClass_FetchAllFields(cur, out _, out _, out IntPtr baseEc, out _);
                cur = baseEc;
            }
            return string.Empty;
        }

        private static float ParseFloatProp(IntPtr ecPtr, string propName, float fallback)
        {
            string s = GetEcProperty(ecPtr, propName);
            if (!string.IsNullOrEmpty(s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) && val > 0.001f)
            {
                return val;
            }
            return fallback;
        }

        private static int ParseIntProp(IntPtr ecPtr, string propName, int fallback)
        {
            string s = GetEcProperty(ecPtr, propName);
            if (!string.IsNullOrEmpty(s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) && val > 0)
            {
                return val;
            }
            return fallback;
        }

        public void Dispose()
        {
            Weapons.Clear();
            GrenadeModel = null;
            FriendlySoldierModel = null;
            EnemySoldierModel = null;
            _sounds?.Dispose();
            _sounds = null;
            _meshes?.Dispose();
            _meshes = null;
            _textures?.Dispose();
            _textures = null;
            _session?.Dispose();
            _session = null;
        }
    }
}
