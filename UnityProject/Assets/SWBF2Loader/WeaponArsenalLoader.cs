using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using SWBF2VR.Loader.Native;

namespace SWBF2VR.Loader
{
    public enum SwbfFaction
    {
        Republic,
        CIS,
        Rebels,
        Empire
    }

    public enum SwbfEra
    {
        CloneWars,
        GalacticCivilWar
    }

    public sealed class FactionLoadout
    {
        public SwbfFaction Faction;
        public string DisplayName;
        public string ShortName;
        public bool IsDroid;
        public Color BoltColor;
        public ImportedModel AssaultModel;
        public ImportedModel SniperModel;
        public ImportedModel HeavyModel;
        public WeaponDefinition AssaultWeapon;
        public WeaponDefinition SniperWeapon;
        public WeaponDefinition HeavyWeapon;
    }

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
        public bool IsLightsaber;
        public bool HasOpticalScope;
        public bool SupportsTwoHandGrip;
        public AudioClip FireSound;
    }

    /// <summary>
    /// Loads a lightweight persistent SWBF2 side-weapon & 4-faction soldier session once at startup
    /// (Republic, CIS, Rebels, Empire) plus authentic SFX decoded selectively from sound/common.bnk.
    /// </summary>
    public sealed class WeaponArsenalLoader : IDisposable
    {
        private static readonly string[] WantedCommonSfx =
        {
            // Blasters & heavy weapons
            "wpn_imp_blaster_fire",
            "wpn_rep_blaster_fire",
            "wpn_all_blaster_fire",
            "wpn_cis_blaster_fire",
            "wpn_imp_pistol_fire",
            "wpn_rep_pistol_fire",
            "wpn_all_pistol_fire",
            "wpn_cis_pistol_fire",
            "wep_all_sniper_01",
            "wpn_sniperrifle_zoomin01",
            "wpn_sniperrifle_zoomout",
            "wpn_cis_rcktlauncher_fire",
            "wpn_all_torplauncher_fire",
            // Grenades & explosions
            "wpn_throw01",
            "wpn_throw02",
            "wpn_throw03",
            "exp_ord_thermaldetonator01",
            "exp_ord_thermaldetonator02",
            "exp_ord_grenade01",
            "exp_ord_grenade02",
            "exp_ord_grenade03",
            "exp_ord_rocket_med01",
            "exp_ord_rocket_med02",
            "exp_ord_rocket_med03",
            // Lightsaber & Force Powers
            "saberon",
            "saberoff",
            "saber_idle02",
            "saber_idle01",
            "saber_deflect01",
            "saber_deflect02",
            "saber_deflect03",
            "ltsaberswing01",
            "ltsaberswing02",
            "ltsaberswing03",
            "ltsaberswing04",
            "ltsaberswing05",
            "ltsaberswing06",
            "saber_throw",
            "saber_twirl",
            "force_push_fire",
            "force_push_impact",
            "whooshl3",
            "whooshr3",
            // Reload, equip, impacts, droid hits, Command Posts, UI
            "com_reload_medium",
            "com_equip_medium",
            "ifc_noammo",
            "imp_laser_metal_02",
            "imp_laser_metal_03",
            "imp_laser_metal_05",
            "imp_laser_stone_03",
            "imp_laser_stone_04",
            "imp_laser_dirt_07",
            "drd_droid_hit_01",
            "drd_droid_hit_02",
            "drd_droid_hit_03",
            "drd_droid_hit_04",
            "com_blg_commandpost_capture",
            "com_blg_commandpost_lost",
            "ui_menumove",
            "ui_menuback"
        };

        public List<WeaponDefinition> Weapons { get; } = new List<WeaponDefinition>();
        public ImportedModel GrenadeModel { get; private set; }
        public ImportedModel FriendlySoldierModel { get; private set; }
        public ImportedModel FriendlySniperModel { get; private set; }
        public ImportedModel EnemySoldierModel { get; private set; }
        public ImportedModel EnemySniperModel { get; private set; }
        public SwbfHumanAnimLibrary HumanAnimations { get; private set; }

        // Authentic SFX (decoded from sound/common.bnk with procedural fallbacks)
        public AudioClip ExplosionSound { get; private set; }
        public AudioClip[] ExplosionSounds { get; private set; } = Array.Empty<AudioClip>();
        public AudioClip[] ThrowSounds { get; private set; } = Array.Empty<AudioClip>();
        public AudioClip ReloadSound { get; private set; }
        public AudioClip SwitchSound { get; private set; }
        public AudioClip HitMarkerSound { get; private set; }
        public AudioClip CaptureSound { get; private set; }
        public AudioClip LostSound { get; private set; }
        public AudioClip SaberIgniteSound { get; private set; }
        public AudioClip SaberRetractSound { get; private set; }
        public AudioClip SaberHumSound { get; private set; }
        public AudioClip SaberDeflectSound { get; private set; }
        public AudioClip[] SaberDeflectSounds { get; private set; } = Array.Empty<AudioClip>();
        public AudioClip[] SaberSwingSounds { get; private set; } = Array.Empty<AudioClip>();
        public AudioClip SaberThrowSound { get; private set; }
        public AudioClip SaberTwirlSound { get; private set; }
        public AudioClip ForcePushFireSound { get; private set; }
        public AudioClip ForcePushImpactSound { get; private set; }
        public AudioClip ForceJumpSound { get; private set; }
        public AudioClip[] LaserImpactSounds { get; private set; } = Array.Empty<AudioClip>();
        public AudioClip[] DroidHitSounds { get; private set; } = Array.Empty<AudioClip>();
        public AudioClip ScopeZoomInSound { get; private set; }
        public AudioClip ScopeZoomOutSound { get; private set; }
        public AudioClip UiClickSound { get; private set; }
        public AudioClip UiBackSound { get; private set; }

        private readonly Dictionary<SwbfFaction, FactionLoadout> _factions = new Dictionary<SwbfFaction, FactionLoadout>();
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
            ushort ingameHandle = _session.QueueLvlRelative("ingame.lvl");

            // Load filtered sub-LVLs from all 4 SWBF2 factions (missing side LVLs are gracefully skipped)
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
                "rep_inf_ep3_sniper",
                "rep_inf_ep3_rocketeer"
            });
            _session.QueueLvlFiltered("side/all.lvl", new[]
            {
                "all_inf_rifleman",
                "all_inf_sniper",
                "all_inf_rocketeer"
            });
            _session.QueueLvlFiltered("side/cis.lvl", new[]
            {
                "cis_inf_rifleman",
                "cis_inf_sniper",
                "cis_inf_rocketeer"
            });

            _session.LoadQueuedBlocking();

            // Decode human ZAABIN animations from ingame.lvl & any bundled sounds from common.lvl
            IntPtr commonLvl = _session.GetLevel(commonHandle);
            _sounds.LoadSoundsFromLevel(commonLvl);

            IntPtr ingameLvl = _session.GetLevel(ingameHandle);
            HumanAnimations = HumanAnimationImporter.LoadFromLevel(ingameLvl);

            // Decode authentic SWBF2 SFX selectively from sound/common.bnk (74 MB bank freed immediately after)
            _sounds.LoadSelectiveSoundsFromBank(lvlPcRoot, "sound/common.bnk", WantedCommonSfx);

            // Bind authentic SWBF2 SFX with procedural fallbacks if sound/common.bnk is absent
            AudioClip impRifleSfx = _sounds.FindFirstClip("wpn_imp_blaster_fire")
                ?? _sounds.CreateProceduralBlasterClip("SFX_E11", 1550f, 190f, 0.16f, 0.35f);
            AudioClip repRifleSfx = _sounds.FindFirstClip("wpn_rep_blaster_fire")
                ?? _sounds.CreateProceduralBlasterClip("SFX_DC15", 1900f, 240f, 0.14f, 0.28f);
            AudioClip allRifleSfx = _sounds.FindFirstClip("wpn_all_blaster_fire")
                ?? _sounds.CreateProceduralBlasterClip("SFX_A280", 1680f, 210f, 0.15f, 0.30f);
            AudioClip cisRifleSfx = _sounds.FindFirstClip("wpn_cis_blaster_fire")
                ?? _sounds.CreateProceduralBlasterClip("SFX_E5", 1420f, 175f, 0.16f, 0.34f);
            AudioClip pistolSfx = _sounds.FindFirstClip("wpn_imp_pistol_fire", "wpn_all_pistol_fire", "wpn_rep_pistol_fire")
                ?? _sounds.CreateProceduralBlasterClip("SFX_Pistol", 2200f, 340f, 0.12f, 0.22f);
            AudioClip sniperSfx = _sounds.FindFirstClip("wep_all_sniper_01")
                ?? _sounds.CreateProceduralBlasterClip("SFX_Sniper", 2600f, 120f, 0.28f, 0.45f);
            AudioClip rocketSfx = _sounds.FindFirstClip("wpn_cis_rcktlauncher_fire", "wpn_all_torplauncher_fire")
                ?? _sounds.CreateProceduralBlasterClip("SFX_Rocket", 420f, 85f, 0.42f, 0.72f);

            ExplosionSounds = _sounds.FindClips(
                "exp_ord_thermaldetonator01", "exp_ord_thermaldetonator02",
                "exp_ord_grenade01", "exp_ord_grenade02", "exp_ord_grenade03",
                "exp_ord_rocket_med01", "exp_ord_rocket_med02", "exp_ord_rocket_med03");
            ExplosionSound = ExplosionSounds.Length > 0
                ? ExplosionSounds[0]
                : _sounds.CreateProceduralExplosionClip("SFX_Explosion", 0.85f);

            ThrowSounds = _sounds.FindClips("wpn_throw01", "wpn_throw02", "wpn_throw03");
            ReloadSound = _sounds.FindFirstClip("com_reload_medium")
                ?? _sounds.CreateProceduralBlasterClip("SFX_Reload", 420f, 920f, 0.18f, 0.10f);
            SwitchSound = _sounds.FindFirstClip("com_equip_medium")
                ?? _sounds.CreateProceduralBlasterClip("SFX_Switch", 620f, 880f, 0.08f, 0.05f);
            HitMarkerSound = _sounds.CreateProceduralBlasterClip("SFX_HitMarker", 1400f, 950f, 0.06f, 0.12f);
            CaptureSound = _sounds.FindFirstClip("com_blg_commandpost_capture")
                ?? _sounds.CreateProceduralBlasterClip("SFX_Capture", 520f, 1040f, 0.45f, 0.04f);
            LostSound = _sounds.FindFirstClip("com_blg_commandpost_lost") ?? CaptureSound;

            SaberIgniteSound = _sounds.FindFirstClip("saberon") ?? _sounds.CreateSaberIgniteClip();
            SaberRetractSound = _sounds.FindFirstClip("saberoff") ?? _sounds.CreateSaberRetractClip();
            SaberHumSound = _sounds.FindFirstClip("saber_idle02", "saber_idle01") ?? _sounds.CreateSaberHumClip();
            SaberDeflectSounds = _sounds.FindClips("saber_deflect01", "saber_deflect02", "saber_deflect03");
            SaberDeflectSound = SaberDeflectSounds.Length > 0 ? SaberDeflectSounds[0] : _sounds.CreateSaberDeflectClip();
            SaberSwingSounds = _sounds.FindClips(
                "ltsaberswing01", "ltsaberswing02", "ltsaberswing03",
                "ltsaberswing04", "ltsaberswing05", "ltsaberswing06");
            SaberThrowSound = _sounds.FindFirstClip("saber_throw", "saber_twirl") ?? SaberDeflectSound;
            SaberTwirlSound = _sounds.FindFirstClip("saber_twirl", "saber_throw") ?? SaberThrowSound;
            ForcePushFireSound = _sounds.FindFirstClip("force_push_fire")
                ?? _sounds.CreateProceduralBlasterClip("SFX_ForcePush", 260f, 55f, 0.45f, 0.65f);
            ForcePushImpactSound = _sounds.FindFirstClip("force_push_impact") ?? ForcePushFireSound;
            ForceJumpSound = _sounds.FindFirstClip("whooshl3", "whooshr3")
                ?? _sounds.CreateProceduralBlasterClip("SFX_ForceJump", 180f, 520f, 0.30f, 0.45f);

            LaserImpactSounds = _sounds.FindClips(
                "imp_laser_metal_02", "imp_laser_metal_03", "imp_laser_metal_05",
                "imp_laser_stone_03", "imp_laser_stone_04", "imp_laser_dirt_07");
            DroidHitSounds = _sounds.FindClips(
                "drd_droid_hit_01", "drd_droid_hit_02", "drd_droid_hit_03", "drd_droid_hit_04");

            ScopeZoomInSound = _sounds.FindFirstClip("wpn_sniperrifle_zoomin01");
            ScopeZoomOutSound = _sounds.FindFirstClip("wpn_sniperrifle_zoomout");
            UiClickSound = _sounds.FindFirstClip("ui_menumove") ?? SwitchSound;
            UiBackSound = _sounds.FindFirstClip("ui_menuback") ?? SwitchSound;

            // Player Weapons (slots 0..7)
            WeaponDefinition impRifle = TryAddWeapon("E-11 Imperial Rifle", "imp_weap_inf_rifle", new[] { "imp_weap_inf_rifle", "imp_1st_weap_inf_rifle" },
                new Color(1.0f, 0.14f, 0.10f), boltSpeed: 115f, boltLen: 2.2f, boltRad: 0.028f,
                defaultDelay: 0.15f, defaultClip: 40, reloadTime: 1.4f, spread: 1.2f,
                auto: true, explosive: false, twoHand: true, fireSfx: impRifleSfx);

            WeaponDefinition repRifle = TryAddWeapon("DC-15A Clone Rifle", "rep_weap_inf_rifle", new[] { "rep_weap_inf_rifle", "rep_1st_weap_inf_rifle" },
                new Color(0.18f, 0.58f, 1.0f), boltSpeed: 125f, boltLen: 2.4f, boltRad: 0.028f,
                defaultDelay: 0.13f, defaultClip: 50, reloadTime: 1.5f, spread: 1.0f,
                auto: true, explosive: false, twoHand: true, fireSfx: repRifleSfx);

            WeaponDefinition allRifle = TryAddWeapon("A280 Rebel Rifle", "all_weap_inf_rifle", new[] { "all_weap_inf_rifle", "imp_weap_inf_rifle" },
                new Color(1.0f, 0.24f, 0.12f), boltSpeed: 120f, boltLen: 2.3f, boltRad: 0.028f,
                defaultDelay: 0.14f, defaultClip: 45, reloadTime: 1.4f, spread: 1.1f,
                auto: true, explosive: false, twoHand: true, fireSfx: allRifleSfx);

            WeaponDefinition cisRifle = TryAddWeapon("E-5 Battle Droid Rifle", "cis_weap_inf_rifle", new[] { "cis_weap_inf_rifle", "imp_weap_inf_rifle" },
                new Color(1.0f, 0.12f, 0.10f), boltSpeed: 115f, boltLen: 2.2f, boltRad: 0.028f,
                defaultDelay: 0.16f, defaultClip: 42, reloadTime: 1.4f, spread: 1.3f,
                auto: true, explosive: false, twoHand: true, fireSfx: cisRifleSfx);

            TryAddWeapon("Blaster Pistol", "imp_weap_inf_pistol", new[] { "imp_weap_inf_pistol", "all_weap_inf_pistol", "imp_1st_weap_inf_pistol" },
                new Color(1.0f, 0.22f, 0.12f), boltSpeed: 105f, boltLen: 1.6f, boltRad: 0.022f,
                defaultDelay: 0.20f, defaultClip: 24, reloadTime: 1.0f, spread: 0.9f,
                auto: false, explosive: false, twoHand: false, fireSfx: pistolSfx);

            WeaponDefinition sniperRifle = TryAddWeapon("Longblaster Sniper Rifle", "imp_weap_inf_sniper", new[] { "imp_weap_inf_sniperrifle", "rep_weap_inf_sniperrifle", "all_weap_inf_sniperrifle" },
                new Color(1.0f, 0.82f, 0.22f), boltSpeed: 220f, boltLen: 4.5f, boltRad: 0.022f,
                defaultDelay: 0.85f, defaultClip: 6, reloadTime: 1.8f, spread: 0.15f,
                auto: false, explosive: false, twoHand: true, fireSfx: sniperSfx, hasScope: true);

            WeaponDefinition rocketLauncher = TryAddWeapon("PLX-1 Rocket Launcher", "imp_weap_inf_rocket_launcher", new[] { "imp_weap_inf_launcher", "all_weap_inf_launcher", "imp_1st_weap_inf_launcher" },
                new Color(1.0f, 0.52f, 0.10f), boltSpeed: 42f, boltLen: 0.85f, boltRad: 0.08f,
                defaultDelay: 1.35f, defaultClip: 4, reloadTime: 2.2f, spread: 0.35f,
                auto: false, explosive: true, twoHand: true, fireSfx: rocketSfx);

            // Final slot: Hero Lightsaber (handled by VRLightsaber)
            Weapons.Add(new WeaponDefinition
            {
                DisplayName = "Jedi Lightsaber",
                EntityClassName = "rep_weap_inf_lightsabre",
                BoltColor = new Color(0.18f, 0.62f, 1.0f),
                ClipSize = 1,
                IsLightsaber = true,
                SupportsTwoHandGrip = false
            });

            // Additional faction-specific 3P sniper/heavy weapons for AI bots
            WeaponDefinition allSniper = BuildWeaponOnly("Rebel Sniper", "all_weap_inf_sniper", new[] { "all_weap_inf_sniperrifle", "imp_weap_inf_sniperrifle" },
                new Color(1.0f, 0.85f, 0.25f), 220f, 4.2f, 0.022f, 0.9f, 6, 1.8f, 0.2f, false, false, true, sniperSfx);
            WeaponDefinition cisSniper = BuildWeaponOnly("Droid Sniper", "cis_weap_inf_sniper", new[] { "cis_weap_inf_sniperrifle", "imp_weap_inf_sniperrifle" },
                new Color(1.0f, 0.28f, 0.18f), 220f, 4.2f, 0.022f, 0.9f, 6, 1.8f, 0.2f, false, false, true, sniperSfx);
            WeaponDefinition repSniper = BuildWeaponOnly("Clone Sniper", "rep_weap_inf_sniper", new[] { "rep_weap_inf_sniperrifle", "imp_weap_inf_sniperrifle" },
                new Color(0.25f, 0.72f, 1.0f), 220f, 4.2f, 0.022f, 0.9f, 6, 1.8f, 0.2f, false, false, true, sniperSfx);

            WeaponDefinition allHeavy = BuildWeaponOnly("Rebel Rocket Launcher", "all_weap_inf_rocket_launcher", new[] { "all_weap_inf_launcher", "imp_weap_inf_launcher" },
                new Color(1.0f, 0.55f, 0.15f), 42f, 0.85f, 0.08f, 1.35f, 4, 2.2f, 0.35f, false, true, true, rocketSfx);
            WeaponDefinition cisHeavy = BuildWeaponOnly("CIS Rocket Launcher", "cis_weap_inf_rocket_launcher", new[] { "cis_weap_inf_launcher", "imp_weap_inf_launcher" },
                new Color(1.0f, 0.45f, 0.12f), 42f, 0.85f, 0.08f, 1.35f, 4, 2.2f, 0.35f, false, true, true, rocketSfx);
            WeaponDefinition repHeavy = BuildWeaponOnly("Clone Rocket Launcher", "rep_weap_inf_rocket_launcher", new[] { "rep_weap_inf_launcher", "imp_weap_inf_launcher" },
                new Color(0.35f, 0.75f, 1.0f), 42f, 0.85f, 0.08f, 1.35f, 4, 2.2f, 0.35f, false, true, true, rocketSfx);

            GrenadeModel = TryLoadFirstModel(new[]
            {
                "com_weap_inf_grenadethermal_ord",
                "com_weap_inf_thermaldetonator_ord",
                "imp_weap_inf_thermaldetonator"
            });

            // Load authentic 25-bone skinned soldier models for all 4 factions
            ImportedModel repAssault = TryLoadFirstModel(new[] { "rep_inf_ep3trooper", "rep_inf_ep3sniper" });
            ImportedModel repSniperM = TryLoadFirstModel(new[] { "rep_inf_ep3sniper", "rep_inf_ep3trooper" });
            ImportedModel repHeavyM = TryLoadFirstModel(new[] { "rep_inf_ep3heavytrooper", "rep_inf_ep3trooper" });

            ImportedModel impAssault = TryLoadFirstModel(new[] { "imp_inf_shocktrooper", "imp_inf_stormtrooper", "imp_inf_scout" });
            ImportedModel impSniperM = TryLoadFirstModel(new[] { "imp_inf_scout", "imp_inf_shocktrooper" });

            ImportedModel allAssault = TryLoadFirstModel(new[] { "all_inf_soldier", "all_inf_tantive4trooper" }) ?? repAssault;
            ImportedModel allSniperM = TryLoadFirstModel(new[] { "all_inf_marksperson", "all_inf_soldier" }) ?? repSniperM;
            ImportedModel allHeavyM = TryLoadFirstModel(new[] { "all_inf_vanguard", "all_inf_soldier" }) ?? allAssault;

            ImportedModel cisAssault = TryLoadFirstModel(new[] { "cis_inf_bdroid", "cis_inf_sbdroid" }) ?? impAssault;
            ImportedModel cisSniperM = TryLoadFirstModel(new[] { "cis_inf_bdroid", "cis_inf_sbdroid" }) ?? impSniperM;
            ImportedModel cisHeavyM = TryLoadFirstModel(new[] { "cis_inf_sbdroid", "cis_inf_bdroid" }) ?? cisAssault;

            _factions[SwbfFaction.Republic] = new FactionLoadout
            {
                Faction = SwbfFaction.Republic,
                DisplayName = "Republic",
                ShortName = "REP",
                IsDroid = false,
                BoltColor = new Color(0.18f, 0.58f, 1.0f),
                AssaultModel = repAssault,
                SniperModel = repSniperM,
                HeavyModel = repHeavyM,
                AssaultWeapon = repRifle,
                SniperWeapon = repSniper,
                HeavyWeapon = repHeavy
            };

            _factions[SwbfFaction.CIS] = new FactionLoadout
            {
                Faction = SwbfFaction.CIS,
                DisplayName = "Separatists",
                ShortName = "CIS",
                IsDroid = true,
                BoltColor = new Color(1.0f, 0.14f, 0.10f),
                AssaultModel = cisAssault,
                SniperModel = cisSniperM,
                HeavyModel = cisHeavyM,
                AssaultWeapon = cisRifle,
                SniperWeapon = cisSniper,
                HeavyWeapon = cisHeavy
            };

            _factions[SwbfFaction.Rebels] = new FactionLoadout
            {
                Faction = SwbfFaction.Rebels,
                DisplayName = "Rebels",
                ShortName = "REB",
                IsDroid = false,
                BoltColor = new Color(1.0f, 0.30f, 0.14f),
                AssaultModel = allAssault,
                SniperModel = allSniperM,
                HeavyModel = allHeavyM,
                AssaultWeapon = allRifle,
                SniperWeapon = allSniper,
                HeavyWeapon = allHeavy
            };

            _factions[SwbfFaction.Empire] = new FactionLoadout
            {
                Faction = SwbfFaction.Empire,
                DisplayName = "Empire",
                ShortName = "IMP",
                IsDroid = false,
                BoltColor = new Color(1.0f, 0.12f, 0.10f),
                AssaultModel = impAssault,
                SniperModel = impSniperM,
                HeavyModel = impAssault,
                AssaultWeapon = impRifle,
                SniperWeapon = sniperRifle,
                HeavyWeapon = rocketLauncher
            };

            // Legacy properties kept populated for backward compatibility
            FriendlySoldierModel = repAssault;
            FriendlySniperModel = repSniperM;
            EnemySoldierModel = impAssault;
            EnemySniperModel = impSniperM;

            Debug.Log($"[SWBF2VR] WeaponArsenalLoader ready: {Weapons.Count} weapons | " +
                      $"REP={(repAssault != null ? repAssault.Name : "Fallback")}, " +
                      $"CIS={(cisAssault != null ? cisAssault.Name : "Fallback")}, " +
                      $"REB={(allAssault != null ? allAssault.Name : "Fallback")}, " +
                      $"IMP={(impAssault != null ? impAssault.Name : "Fallback")}.");
        }

        public FactionLoadout GetFactionLoadout(SwbfFaction faction)
        {
            if (_factions.TryGetValue(faction, out FactionLoadout loadout))
                return loadout;
            return null;
        }

        public static AudioClip PickRandom(AudioClip[] clips, AudioClip fallback = null)
        {
            if (clips != null && clips.Length > 0)
                return clips[UnityEngine.Random.Range(0, clips.Length)];
            return fallback;
        }

        private WeaponDefinition TryAddWeapon(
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
            AudioClip fireSfx,
            bool hasScope = false)
        {
            WeaponDefinition def = BuildWeaponOnly(
                displayName, entityClassName, fallbackModelNames,
                boltColor, boltSpeed, boltLen, boltRad,
                defaultDelay, defaultClip, reloadTime, spread,
                auto, explosive, twoHand, fireSfx, hasScope);
            Weapons.Add(def);
            return def;
        }

        private WeaponDefinition BuildWeaponOnly(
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
            AudioClip fireSfx,
            bool hasScope = false)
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
                if (sz.x > sz.z * 1.35f && sz.x >= sz.y)
                {
                    rotEuler = new Vector3(0f, -90f, 0f);
                    float barrelHalf = sz.x * 0.5f;
                    muzzleLocal = new Vector3(0f, b.center.y, barrelHalf + 0.04f);
                    posOffset = new Vector3(0f, -0.02f, barrelHalf * 0.35f);
                }
                else
                {
                    float barrelLen = Mathf.Max(0.25f, b.max.z);
                    muzzleLocal = new Vector3(b.center.x, b.center.y + 0.02f, barrelLen + 0.04f);
                    posOffset = new Vector3(-b.center.x, -b.min.y * 0.35f, 0.05f);
                }
            }

            return new WeaponDefinition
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
                HasOpticalScope = hasScope,
                SupportsTwoHandGrip = twoHand,
                FireSound = fireSfx
            };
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
            _factions.Clear();
            GrenadeModel = null;
            FriendlySoldierModel = null;
            FriendlySniperModel = null;
            EnemySoldierModel = null;
            EnemySniperModel = null;
            HumanAnimations = null;
            ExplosionSounds = Array.Empty<AudioClip>();
            ThrowSounds = Array.Empty<AudioClip>();
            SaberDeflectSounds = Array.Empty<AudioClip>();
            SaberSwingSounds = Array.Empty<AudioClip>();
            LaserImpactSounds = Array.Empty<AudioClip>();
            DroidHitSounds = Array.Empty<AudioClip>();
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
