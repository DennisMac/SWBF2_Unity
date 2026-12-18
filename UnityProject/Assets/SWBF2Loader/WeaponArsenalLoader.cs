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

    public enum VehicleArchetype
    {
        SpeederBike,
        HoverTank,
        Walker,
        Starfighter
    }

    public sealed class VehicleDefinition
    {
        public string Id;
        public string DisplayName;
        public VehicleArchetype Archetype;
        public SwbfFaction Faction;
        public ImportedModel Model;
        public float MaxHealth;
        public float MaxSpeed;
        public float BoostSpeed;
        public float TurnSpeed;
        public float HoverHeight;
        public Vector3 SeatLocalOffset;
        public Vector3 ChaseLocalOffset;
        public bool HasBakedChaseOffset;
        public Vector3[] MuzzleLocalOffsets;
        public Color PrimaryBoltColor;
        public float PrimaryBoltSpeed;
        public float PrimaryBoltLength;
        public float PrimaryBoltRadius;
        public float PrimaryShotDelay;
        public float PrimaryDamage;
        public bool HasSecondaryRockets;
        public float SecondaryCooldown;
        public AudioClip PrimaryFireSound;
        public AudioClip SecondaryFireSound;
        public AudioClip EngineLoopSound;
        public AudioClip[] FootstepSounds;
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
            "ui_menuback",
            // Vehicle cannons, engine loops & walker footsteps
            "wpn_spdrbike_blaster_fire",
            "eng_speederbike_mid_lp",
            "wpn_atst_headblaster_fire",
            "eng_walker_mid_lp",
            "atst_leg_up01",
            "atst_leg_up02",
            "wpn_ift_blaster_fire",
            "wpn_ift_missile_fire",
            "eng_interceptortank_mid_lp",
            "wpn_aat_mainblaster_fire",
            "wpn_aat_misslelauncher_fire",
            "eng_aat_mid_lp",
            "wpn_stap_blaster_fire",
            "eng_stap_mid_lp",
            "wpn_cmbtspdr_blaster_fire",
            "eng_combatspeeder_mid_lp",
            "wpn_snowspder_blaster_fire",
            "eng_snowspeeder_mid_lp",
            "wpn_tie_blaster_long",
            "wpn_xwing_blaster_fire",
            "wpn_jedistrftr_blaster_fire",
            "wpn_drdfghtr_blaster_fire",
            "eng_repgunship_mid_lp",
            // Medical & GNK Gonk support droids
            "droid_gonk_01",
            "droid_gonk_02",
            "droid_gonk_03",
            "droid_gonk_04"
        };

        public List<WeaponDefinition> Weapons { get; } = new List<WeaponDefinition>();
        public List<VehicleDefinition> Vehicles { get; } = new List<VehicleDefinition>();
        public ImportedModel GrenadeModel { get; private set; }
        public ImportedModel CommandPostModel { get; private set; }
        public ImportedModel RepublicIconModel { get; private set; }
        public ImportedModel CisIconModel { get; private set; }
        public ImportedModel RebelIconModel { get; private set; }
        public ImportedModel EmpireIconModel { get; private set; }
        public ImportedModel MedicalDroidModel { get; private set; }
        public ImportedModel AmmoDroidModel { get; private set; }
        public ImportedModel HealthIconModel { get; private set; }
        public ImportedModel AmmoIconModel { get; private set; }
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
        public AudioClip[] GonkSounds { get; private set; } = Array.Empty<AudioClip>();
        public AudioClip MedicalHealSound { get; private set; }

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

            // Load filtered infantry + complete iconic vehicle roster from all 4 SWBF2 factions
            _session.QueueLvlFiltered("side/imp.lvl", new[]
            {
                "imp_inf_rifleman_desert",
                "imp_inf_sniper",
                "imp_inf_rocketeer",
                "imp_inf_officer",
                "imp_hover_speederbike",
                "imp_hover_fightertank",
                "imp_walk_atst",
                "imp_walk_atat",
                "imp_fly_tiefighter_sc",
                "imp_fly_tieinterceptor",
                "imp_fly_tiebomber_sc",
                "imp_fly_trooptrans"
            });
            _session.QueueLvlFiltered("side/rep.lvl", new[]
            {
                "rep_inf_ep3_rifleman",
                "rep_inf_ep3_sniper",
                "rep_inf_ep3_rocketeer",
                "rep_hover_barcspeeder",
                "rep_hover_fightertank",
                "rep_walk_oneman_atst",
                "rep_walk_atte",
                "rep_fly_anakinstarfighter_sc",
                "rep_fly_arc170fighter_sc",
                "rep_fly_arc170fighter_dome",
                "rep_fly_vwing",
                "rep_fly_gunship_sc"
            });
            _session.QueueLvlFiltered("side/all.lvl", new[]
            {
                "all_inf_rifleman",
                "all_inf_sniper",
                "all_inf_rocketeer",
                "all_fly_snowspeeder",
                "all_fly_xwing_sc",
                "all_fly_ywing_sc",
                "all_fly_awing",
                "all_hover_combatspeeder",
                "all_walk_tauntaun"
            });
            _session.QueueLvlFiltered("side/cis.lvl", new[]
            {
                "cis_inf_rifleman",
                "cis_inf_sniper",
                "cis_inf_rocketeer",
                "cis_hover_aat",
                "cis_hover_stap",
                "cis_tread_hailfire",
                "cis_tread_snailtank",
                "cis_walk_spider",
                "cis_fly_droidfighter_sc",
                "cis_fly_tridroidfighter",
                "cis_fly_greviousfighter",
                "cis_fly_droidgunship",
                "cis_fly_maf"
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
            GonkSounds = _sounds.FindClips("droid_gonk_01", "droid_gonk_02", "droid_gonk_03", "droid_gonk_04");
            MedicalHealSound = _sounds.CreateProceduralBlasterClip("SFX_MedHeal", 640f, 1180f, 0.22f, 0.02f);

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

            // Authentic Command Post pedestal, faction holo emblems & support droids from ingame.lvl
            CommandPostModel = TryLoadFirstModel(new[] { "com_bldg_controlzone" });
            RepublicIconModel = TryLoadFirstModel(new[] { "com_icon_republic" });
            CisIconModel = TryLoadFirstModel(new[] { "com_icon_cis" });
            RebelIconModel = TryLoadFirstModel(new[] { "com_icon_alliance" });
            EmpireIconModel = TryLoadFirstModel(new[] { "com_icon_imperial" });
            MedicalDroidModel = TryLoadFirstModel(new[] { "com_item_healthrecharge" });
            AmmoDroidModel = TryLoadFirstModel(new[] { "com_item_weaponrecharge" });
            HealthIconModel = TryLoadFirstModel(new[] { "com_icon_health" });
            AmmoIconModel = TryLoadFirstModel(new[] { "com_icon_ammo" });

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

            LoadVehicles(impRifleSfx, repRifleSfx, allRifleSfx, cisRifleSfx, rocketSfx);

            Debug.Log($"[SWBF2VR] WeaponArsenalLoader ready: {Weapons.Count} weapons, {Vehicles.Count} vehicles | " +
                      $"REP={(repAssault != null ? repAssault.Name : "Fallback")}, " +
                      $"CIS={(cisAssault != null ? cisAssault.Name : "Fallback")}, " +
                      $"REB={(allAssault != null ? allAssault.Name : "Fallback")}, " +
                      $"IMP={(impAssault != null ? impAssault.Name : "Fallback")}.");
        }

        private void LoadVehicles(AudioClip impRifleSfx, AudioClip repRifleSfx, AudioClip allRifleSfx, AudioClip cisRifleSfx, AudioClip rocketSfx)
        {
            AudioClip[] walkerSteps = _sounds.FindClips("atst_leg_up01", "atst_leg_up02");
            AudioClip spdrFire = _sounds.FindFirstClip("wpn_spdrbike_blaster_fire") ?? impRifleSfx;
            AudioClip spdrEng = _sounds.FindFirstClip("eng_speederbike_mid_lp");
            AudioClip stapFire = _sounds.FindFirstClip("wpn_stap_blaster_fire") ?? cisRifleSfx;
            AudioClip stapEng = _sounds.FindFirstClip("eng_stap_mid_lp") ?? spdrEng;
            AudioClip iftFire = _sounds.FindFirstClip("wpn_ift_blaster_fire") ?? repRifleSfx;
            AudioClip iftMsl = _sounds.FindFirstClip("wpn_ift_missile_fire") ?? rocketSfx;
            AudioClip iftEng = _sounds.FindFirstClip("eng_interceptortank_mid_lp");
            AudioClip aatFire = _sounds.FindFirstClip("wpn_aat_mainblaster_fire") ?? cisRifleSfx;
            AudioClip aatMsl = _sounds.FindFirstClip("wpn_aat_misslelauncher_fire") ?? rocketSfx;
            AudioClip aatEng = _sounds.FindFirstClip("eng_aat_mid_lp") ?? iftEng;
            AudioClip cmbtFire = _sounds.FindFirstClip("wpn_cmbtspdr_blaster_fire") ?? allRifleSfx;
            AudioClip cmbtEng = _sounds.FindFirstClip("eng_combatspeeder_mid_lp") ?? iftEng;
            AudioClip atstFire = _sounds.FindFirstClip("wpn_atst_headblaster_fire") ?? impRifleSfx;
            AudioClip walkEng = _sounds.FindFirstClip("eng_walker_mid_lp");
            AudioClip snowFire = _sounds.FindFirstClip("wpn_snowspder_blaster_fire") ?? allRifleSfx;
            AudioClip snowEng = _sounds.FindFirstClip("eng_snowspeeder_mid_lp") ?? spdrEng;
            AudioClip tieFire = _sounds.FindFirstClip("wpn_tie_blaster_long") ?? impRifleSfx;
            AudioClip xwingFire = _sounds.FindFirstClip("wpn_xwing_blaster_fire") ?? snowFire;
            AudioClip jediFire = _sounds.FindFirstClip("wpn_jedistrftr_blaster_fire") ?? repRifleSfx;
            AudioClip droidFtrFire = _sounds.FindFirstClip("wpn_drdfghtr_blaster_fire") ?? cisRifleSfx;
            AudioClip gunshipEng = _sounds.FindFirstClip("eng_repgunship_mid_lp") ?? snowEng;

            // === Speeder Bikes ===
            TryAddVehicle("imp_hover_speederbike", "74-Z Speeder Bike", VehicleArchetype.SpeederBike, SwbfFaction.Empire,
                new[] { "imp_hover_speederbike" }, maxHp: 320f, maxSpeed: 26f, boostSpeed: 40f, turnSpeed: 98f, hoverHeight: 1.05f,
                boltColor: new Color(1.0f, 0.20f, 0.12f), boltSpeed: 165f, boltLen: 3.2f, boltRad: 0.045f, shotDelay: 0.14f, damage: 45f,
                hasRockets: false, fireSfx: spdrFire, secondarySfx: null, engineSfx: spdrEng, stepSfx: null);

            TryAddVehicle("rep_hover_barcspeeder", "Republic BARC Speeder", VehicleArchetype.SpeederBike, SwbfFaction.Republic,
                new[] { "rep_hover_barcspeeder" }, maxHp: 340f, maxSpeed: 27f, boostSpeed: 42f, turnSpeed: 96f, hoverHeight: 1.0f,
                boltColor: new Color(0.20f, 0.65f, 1.0f), boltSpeed: 170f, boltLen: 3.3f, boltRad: 0.045f, shotDelay: 0.14f, damage: 48f,
                hasRockets: false, fireSfx: repRifleSfx, secondarySfx: null, engineSfx: spdrEng, stepSfx: null);

            TryAddVehicle("cis_hover_stap", "CIS STAP Speeder", VehicleArchetype.SpeederBike, SwbfFaction.CIS,
                new[] { "cis_hover_stap" }, maxHp: 280f, maxSpeed: 24f, boostSpeed: 36f, turnSpeed: 105f, hoverHeight: 0.95f,
                boltColor: new Color(1.0f, 0.18f, 0.12f), boltSpeed: 165f, boltLen: 3.0f, boltRad: 0.045f, shotDelay: 0.14f, damage: 45f,
                hasRockets: false, fireSfx: stapFire, secondarySfx: null, engineSfx: stapEng, stepSfx: null);

            // === Hovertanks & Ground Armor ===
            TryAddVehicle("rep_hover_fightertank", "TX-130 Fighter Tank", VehicleArchetype.HoverTank, SwbfFaction.Republic,
                new[] { "rep_hover_fightertank" }, maxHp: 850f, maxSpeed: 18f, boostSpeed: 26f, turnSpeed: 72f, hoverHeight: 0.95f,
                boltColor: new Color(0.20f, 0.65f, 1.0f), boltSpeed: 155f, boltLen: 4.2f, boltRad: 0.065f, shotDelay: 0.22f, damage: 75f,
                hasRockets: true, fireSfx: iftFire, secondarySfx: iftMsl, engineSfx: iftEng, stepSfx: null);

            TryAddVehicle("imp_hover_fightertank", "Imperial IFT-T Tank", VehicleArchetype.HoverTank, SwbfFaction.Empire,
                new[] { "imp_hover_fightertank" }, maxHp: 850f, maxSpeed: 18f, boostSpeed: 26f, turnSpeed: 72f, hoverHeight: 0.95f,
                boltColor: new Color(0.22f, 1.0f, 0.30f), boltSpeed: 155f, boltLen: 4.2f, boltRad: 0.065f, shotDelay: 0.22f, damage: 75f,
                hasRockets: true, fireSfx: iftFire, secondarySfx: iftMsl, engineSfx: iftEng, stepSfx: null);

            TryAddVehicle("all_hover_combatspeeder", "AAC-1 Rebel Tank", VehicleArchetype.HoverTank, SwbfFaction.Rebels,
                new[] { "all_hover_tank" }, maxHp: 800f, maxSpeed: 17f, boostSpeed: 24f, turnSpeed: 70f, hoverHeight: 0.85f,
                boltColor: new Color(1.0f, 0.26f, 0.14f), boltSpeed: 155f, boltLen: 4.0f, boltRad: 0.065f, shotDelay: 0.22f, damage: 75f,
                hasRockets: true, fireSfx: cmbtFire, secondarySfx: rocketSfx, engineSfx: cmbtEng, stepSfx: null);

            TryAddVehicle("cis_hover_aat", "CIS AAT Hovertank", VehicleArchetype.HoverTank, SwbfFaction.CIS,
                new[] { "cis_hover_aat" }, maxHp: 900f, maxSpeed: 15f, boostSpeed: 21f, turnSpeed: 64f, hoverHeight: 0.90f,
                boltColor: new Color(1.0f, 0.16f, 0.12f), boltSpeed: 150f, boltLen: 4.4f, boltRad: 0.075f, shotDelay: 0.26f, damage: 85f,
                hasRockets: true, fireSfx: aatFire, secondarySfx: aatMsl, engineSfx: aatEng, stepSfx: null);

            TryAddVehicle("cis_tread_hailfire", "CIS Hailfire Droid", VehicleArchetype.HoverTank, SwbfFaction.CIS,
                new[] { "cis_tread_hailfire" }, maxHp: 680f, maxSpeed: 20f, boostSpeed: 28f, turnSpeed: 76f, hoverHeight: 0.12f,
                boltColor: new Color(1.0f, 0.18f, 0.12f), boltSpeed: 155f, boltLen: 3.6f, boltRad: 0.06f, shotDelay: 0.18f, damage: 65f,
                hasRockets: true, fireSfx: aatFire, secondarySfx: aatMsl, engineSfx: aatEng, stepSfx: null);

            TryAddVehicle("cis_tread_snailtank", "CIS Snail Tank", VehicleArchetype.HoverTank, SwbfFaction.CIS,
                new[] { "cis_tread_tank" }, maxHp: 1100f, maxSpeed: 14f, boostSpeed: 19f, turnSpeed: 56f, hoverHeight: 0.10f,
                boltColor: new Color(1.0f, 0.16f, 0.12f), boltSpeed: 155f, boltLen: 4.6f, boltRad: 0.08f, shotDelay: 0.24f, damage: 90f,
                hasRockets: true, fireSfx: aatFire, secondarySfx: aatMsl, engineSfx: aatEng, stepSfx: null);

            // === Walkers & Mounts ===
            TryAddVehicle("imp_walk_atst", "Imperial AT-ST Walker", VehicleArchetype.Walker, SwbfFaction.Empire,
                new[] { "imp_walk_atst" }, maxHp: 950f, maxSpeed: 11f, boostSpeed: 15f, turnSpeed: 58f, hoverHeight: 0.05f,
                boltColor: new Color(0.25f, 1.0f, 0.32f), boltSpeed: 150f, boltLen: 4.5f, boltRad: 0.075f, shotDelay: 0.24f, damage: 85f,
                hasRockets: true, fireSfx: atstFire, secondarySfx: rocketSfx, engineSfx: walkEng, stepSfx: walkerSteps);

            TryAddVehicle("imp_walk_atat", "Imperial AT-AT Walker", VehicleArchetype.Walker, SwbfFaction.Empire,
                new[] { "imp_walk_atat" }, maxHp: 3500f, maxSpeed: 7.5f, boostSpeed: 10f, turnSpeed: 32f, hoverHeight: 0.05f,
                boltColor: new Color(1.0f, 0.16f, 0.12f), boltSpeed: 165f, boltLen: 6.0f, boltRad: 0.11f, shotDelay: 0.35f, damage: 135f,
                hasRockets: true, fireSfx: atstFire, secondarySfx: rocketSfx, engineSfx: walkEng, stepSfx: walkerSteps);

            TryAddVehicle("rep_walk_oneman_atst", "Republic AT-RT Walker", VehicleArchetype.Walker, SwbfFaction.Republic,
                new[] { "rep_walk_oneman_atst" }, maxHp: 480f, maxSpeed: 15f, boostSpeed: 21f, turnSpeed: 84f, hoverHeight: 0.05f,
                boltColor: new Color(0.20f, 0.65f, 1.0f), boltSpeed: 165f, boltLen: 3.6f, boltRad: 0.055f, shotDelay: 0.16f, damage: 55f,
                hasRockets: false, fireSfx: repRifleSfx, secondarySfx: null, engineSfx: walkEng, stepSfx: walkerSteps);

            TryAddVehicle("rep_walk_atte", "Republic AT-TE Walker", VehicleArchetype.Walker, SwbfFaction.Republic,
                new[] { "rep_walk_atte" }, maxHp: 2200f, maxSpeed: 9.5f, boostSpeed: 13f, turnSpeed: 42f, hoverHeight: 0.05f,
                boltColor: new Color(0.22f, 0.72f, 1.0f), boltSpeed: 160f, boltLen: 5.0f, boltRad: 0.09f, shotDelay: 0.28f, damage: 110f,
                hasRockets: true, fireSfx: iftFire, secondarySfx: iftMsl, engineSfx: walkEng, stepSfx: walkerSteps);

            TryAddVehicle("cis_walk_spider", "CIS Spider Walker", VehicleArchetype.Walker, SwbfFaction.CIS,
                new[] { "cis_walk_spider" }, maxHp: 1150f, maxSpeed: 10.5f, boostSpeed: 14f, turnSpeed: 54f, hoverHeight: 0.05f,
                boltColor: new Color(1.0f, 0.18f, 0.12f), boltSpeed: 155f, boltLen: 4.8f, boltRad: 0.085f, shotDelay: 0.30f, damage: 100f,
                hasRockets: true, fireSfx: aatFire, secondarySfx: aatMsl, engineSfx: walkEng, stepSfx: walkerSteps);

            TryAddVehicle("all_walk_tauntaun", "Hoth Tauntaun", VehicleArchetype.Walker, SwbfFaction.Rebels,
                new[] { "all_walk_tauntaun" }, maxHp: 260f, maxSpeed: 17f, boostSpeed: 24f, turnSpeed: 96f, hoverHeight: 0.05f,
                boltColor: new Color(1.0f, 0.28f, 0.14f), boltSpeed: 145f, boltLen: 2.6f, boltRad: 0.038f, shotDelay: 0.18f, damage: 40f,
                hasRockets: false, fireSfx: allRifleSfx, secondarySfx: null, engineSfx: null, stepSfx: null);

            // === Classic Trilogy Starfighters & Airspeeders ===
            TryAddVehicle("all_fly_xwing", "X-Wing Starfighter", VehicleArchetype.Starfighter, SwbfFaction.Rebels,
                new[] { "all_fly_xwing" }, maxHp: 580f, maxSpeed: 38f, boostSpeed: 60f, turnSpeed: 84f, hoverHeight: 2.2f,
                boltColor: new Color(1.0f, 0.18f, 0.12f), boltSpeed: 210f, boltLen: 4.8f, boltRad: 0.065f, shotDelay: 0.14f, damage: 72f,
                hasRockets: true, fireSfx: xwingFire, secondarySfx: rocketSfx, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("all_fly_ywing", "Y-Wing Bomber", VehicleArchetype.Starfighter, SwbfFaction.Rebels,
                new[] { "all_fly_ywing" }, maxHp: 760f, maxSpeed: 32f, boostSpeed: 50f, turnSpeed: 70f, hoverHeight: 2.4f,
                boltColor: new Color(1.0f, 0.24f, 0.14f), boltSpeed: 195f, boltLen: 4.6f, boltRad: 0.07f, shotDelay: 0.18f, damage: 78f,
                hasRockets: true, fireSfx: xwingFire, secondarySfx: rocketSfx, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("all_fly_awing", "A-Wing Interceptor", VehicleArchetype.Starfighter, SwbfFaction.Rebels,
                new[] { "all_fly_awing" }, maxHp: 440f, maxSpeed: 44f, boostSpeed: 68f, turnSpeed: 98f, hoverHeight: 2.2f,
                boltColor: new Color(1.0f, 0.20f, 0.12f), boltSpeed: 220f, boltLen: 4.2f, boltRad: 0.055f, shotDelay: 0.11f, damage: 60f,
                hasRockets: false, fireSfx: xwingFire, secondarySfx: null, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("all_fly_snowspeeder", "T-47 Snowspeeder", VehicleArchetype.Starfighter, SwbfFaction.Rebels,
                new[] { "all_fly_snowspeeder" }, maxHp: 520f, maxSpeed: 34f, boostSpeed: 54f, turnSpeed: 78f, hoverHeight: 2.2f,
                boltColor: new Color(1.0f, 0.22f, 0.12f), boltSpeed: 190f, boltLen: 4.4f, boltRad: 0.065f, shotDelay: 0.16f, damage: 70f,
                hasRockets: false, fireSfx: snowFire, secondarySfx: null, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("imp_fly_tiefighter", "TIE Fighter", VehicleArchetype.Starfighter, SwbfFaction.Empire,
                new[] { "imp_fly_tiefighter" }, maxHp: 440f, maxSpeed: 38f, boostSpeed: 60f, turnSpeed: 88f, hoverHeight: 2.6f,
                boltColor: new Color(0.22f, 1.0f, 0.30f), boltSpeed: 210f, boltLen: 4.4f, boltRad: 0.06f, shotDelay: 0.14f, damage: 64f,
                hasRockets: false, fireSfx: tieFire, secondarySfx: null, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("imp_fly_tieinterceptor", "TIE Interceptor", VehicleArchetype.Starfighter, SwbfFaction.Empire,
                new[] { "imp_fly_tieinterceptor" }, maxHp: 460f, maxSpeed: 42f, boostSpeed: 65f, turnSpeed: 94f, hoverHeight: 2.6f,
                boltColor: new Color(0.22f, 1.0f, 0.30f), boltSpeed: 215f, boltLen: 4.6f, boltRad: 0.06f, shotDelay: 0.12f, damage: 66f,
                hasRockets: false, fireSfx: tieFire, secondarySfx: null, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("imp_fly_tiebomber", "TIE Bomber", VehicleArchetype.Starfighter, SwbfFaction.Empire,
                new[] { "imp_fly_tiebomber" }, maxHp: 740f, maxSpeed: 32f, boostSpeed: 50f, turnSpeed: 70f, hoverHeight: 2.6f,
                boltColor: new Color(0.22f, 1.0f, 0.30f), boltSpeed: 195f, boltLen: 4.6f, boltRad: 0.07f, shotDelay: 0.18f, damage: 76f,
                hasRockets: true, fireSfx: tieFire, secondarySfx: rocketSfx, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("imp_fly_trooptrans", "Imperial Landing Shuttle", VehicleArchetype.Starfighter, SwbfFaction.Empire,
                new[] { "imp_fly_shuttleproto", "imp_fly_trooptrans" }, maxHp: 1100f, maxSpeed: 30f, boostSpeed: 46f, turnSpeed: 60f, hoverHeight: 3.0f,
                boltColor: new Color(0.22f, 1.0f, 0.30f), boltSpeed: 195f, boltLen: 4.8f, boltRad: 0.075f, shotDelay: 0.20f, damage: 80f,
                hasRockets: true, fireSfx: tieFire, secondarySfx: rocketSfx, engineSfx: gunshipEng, stepSfx: null);

            // === Clone Wars Starfighters & Gunships ===
            TryAddVehicle("rep_fly_anakinstarfighter", "Jedi Starfighter", VehicleArchetype.Starfighter, SwbfFaction.Republic,
                new[] { "rep_fly_anakinstarfighter" }, maxHp: 520f, maxSpeed: 43f, boostSpeed: 66f, turnSpeed: 96f, hoverHeight: 2.2f,
                boltColor: new Color(0.22f, 1.0f, 0.34f), boltSpeed: 220f, boltLen: 4.5f, boltRad: 0.06f, shotDelay: 0.12f, damage: 66f,
                hasRockets: false, fireSfx: jediFire, secondarySfx: null, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("rep_fly_arc170fighter", "ARC-170 Starfighter", VehicleArchetype.Starfighter, SwbfFaction.Republic,
                new[] { "rep_fly_arc170fighter" }, maxHp: 720f, maxSpeed: 36f, boostSpeed: 56f, turnSpeed: 78f, hoverHeight: 2.5f,
                boltColor: new Color(0.20f, 0.68f, 1.0f), boltSpeed: 205f, boltLen: 4.8f, boltRad: 0.07f, shotDelay: 0.15f, damage: 76f,
                hasRockets: true, fireSfx: jediFire, secondarySfx: iftMsl, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("rep_fly_vwing", "V-Wing Starfighter", VehicleArchetype.Starfighter, SwbfFaction.Republic,
                new[] { "rep_fly_vwing" }, maxHp: 460f, maxSpeed: 42f, boostSpeed: 64f, turnSpeed: 94f, hoverHeight: 2.2f,
                boltColor: new Color(0.20f, 0.68f, 1.0f), boltSpeed: 215f, boltLen: 4.2f, boltRad: 0.055f, shotDelay: 0.12f, damage: 62f,
                hasRockets: false, fireSfx: jediFire, secondarySfx: null, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("rep_fly_gunship", "LAAT/i Republic Gunship", VehicleArchetype.Starfighter, SwbfFaction.Republic,
                new[] { "rep_la_at_gunship" }, maxHp: 1200f, maxSpeed: 30f, boostSpeed: 48f, turnSpeed: 64f, hoverHeight: 2.8f,
                boltColor: new Color(0.22f, 1.0f, 0.34f), boltSpeed: 200f, boltLen: 5.0f, boltRad: 0.08f, shotDelay: 0.16f, damage: 82f,
                hasRockets: true, fireSfx: jediFire, secondarySfx: iftMsl, engineSfx: gunshipEng, stepSfx: null);

            TryAddVehicle("cis_fly_droidfighter", "Vulture Droid Fighter", VehicleArchetype.Starfighter, SwbfFaction.CIS,
                new[] { "cis_fly_droidfighter" }, maxHp: 440f, maxSpeed: 40f, boostSpeed: 62f, turnSpeed: 92f, hoverHeight: 2.2f,
                boltColor: new Color(1.0f, 0.18f, 0.12f), boltSpeed: 210f, boltLen: 4.3f, boltRad: 0.058f, shotDelay: 0.13f, damage: 62f,
                hasRockets: false, fireSfx: droidFtrFire, secondarySfx: null, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("cis_fly_tridroidfighter", "Droid Tri-Fighter", VehicleArchetype.Starfighter, SwbfFaction.CIS,
                new[] { "cis_fly_tridroidfighter" }, maxHp: 480f, maxSpeed: 43f, boostSpeed: 66f, turnSpeed: 96f, hoverHeight: 2.4f,
                boltColor: new Color(1.0f, 0.18f, 0.12f), boltSpeed: 215f, boltLen: 4.5f, boltRad: 0.06f, shotDelay: 0.11f, damage: 66f,
                hasRockets: false, fireSfx: droidFtrFire, secondarySfx: null, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("cis_fly_greviousfighter", "Grievous's Starfighter", VehicleArchetype.Starfighter, SwbfFaction.CIS,
                new[] { "cis_fly_greviousfighter" }, maxHp: 620f, maxSpeed: 40f, boostSpeed: 62f, turnSpeed: 88f, hoverHeight: 2.2f,
                boltColor: new Color(1.0f, 0.22f, 0.12f), boltSpeed: 215f, boltLen: 4.6f, boltRad: 0.065f, shotDelay: 0.13f, damage: 72f,
                hasRockets: true, fireSfx: droidFtrFire, secondarySfx: aatMsl, engineSfx: snowEng, stepSfx: null);

            TryAddVehicle("cis_fly_droidgunship", "CIS Droid Gunship", VehicleArchetype.Starfighter, SwbfFaction.CIS,
                new[] { "cis_fly_droidgunship" }, maxHp: 1150f, maxSpeed: 30f, boostSpeed: 46f, turnSpeed: 62f, hoverHeight: 2.8f,
                boltColor: new Color(1.0f, 0.16f, 0.12f), boltSpeed: 195f, boltLen: 4.8f, boltRad: 0.08f, shotDelay: 0.18f, damage: 82f,
                hasRockets: true, fireSfx: droidFtrFire, secondarySfx: aatMsl, engineSfx: gunshipEng, stepSfx: null);

            TryAddVehicle("cis_fly_maf", "CIS MAF Gunship", VehicleArchetype.Starfighter, SwbfFaction.CIS,
                new[] { "cis_fly_maf" }, maxHp: 900f, maxSpeed: 32f, boostSpeed: 48f, turnSpeed: 68f, hoverHeight: 2.5f,
                boltColor: new Color(1.0f, 0.18f, 0.12f), boltSpeed: 195f, boltLen: 4.6f, boltRad: 0.075f, shotDelay: 0.18f, damage: 78f,
                hasRockets: true, fireSfx: droidFtrFire, secondarySfx: aatMsl, engineSfx: gunshipEng, stepSfx: null);
        }

        // Hand-tuned VR 1P Cockpit & 3P Chase camera positions (baked from Vehicle Gallery session)
        private static readonly Dictionary<string, (Vector3 seat1P, Vector3 chase3P)> BakedVehicleCameras =
            new Dictionary<string, (Vector3, Vector3)>(StringComparer.OrdinalIgnoreCase)
            {
                { "rep_hover_barcspeeder",   (new Vector3(0f, 1.61f, -0.85f), new Vector3(0f, 2.78f, -4.60f)) },
                { "imp_hover_speederbike",   (new Vector3(0f, 1.42f, -0.05f), new Vector3(0f, 2.59f, -4.60f)) },
                { "cis_hover_stap",          (new Vector3(0f, 2.74f, -0.60f), new Vector3(0f, 3.76f, -4.60f)) },
                { "all_fly_xwing",           (new Vector3(0f, 2.56f,  0.95f), new Vector3(0f, 5.66f, -10.50f)) },
                { "all_fly_ywing",           (new Vector3(0f, 3.31f,  3.50f), new Vector3(0f, 5.61f, -10.50f)) },
                { "all_fly_snowspeeder",     (new Vector3(0f, 1.08f, -0.03f), new Vector3(0f, 4.18f, -10.50f)) },
                { "imp_fly_tiefighter",      (new Vector3(0f, 4.19f,  0.25f), new Vector3(0f, 11.19f, -10.50f)) },
                { "imp_fly_tieinterceptor",  (new Vector3(0f, 2.71f,  0.61f), new Vector3(0f, 8.20f, -8.93f)) },
                { "imp_fly_tiebomber",       (new Vector3(0f, 2.79f,  2.21f), new Vector3(0f, 8.14f, -10.50f)) },
                { "imp_fly_trooptrans",      (new Vector3(0f, 4.60f,  2.25f), new Vector3(0f, 11.67f, -10.50f)) },
                { "cis_tread_snailtank",     (new Vector3(0f, 4.50f,  0.15f), new Vector3(0f, 8.14f, -8.50f)) },
                { "cis_tread_hailfire",      (new Vector3(0f, 5.49f,  0.15f), new Vector3(0f, 10.21f, -8.50f)) },
                { "all_hover_combatspeeder", (new Vector3(0f, 2.11f,  0.11f), new Vector3(0f, 4.83f, -8.50f)) },
                { "imp_hover_fightertank",   (new Vector3(0f, 2.92f, -2.75f), new Vector3(0f, 4.78f, -8.50f)) },
                { "rep_hover_fightertank",   (new Vector3(0f, 2.80f, -2.80f), new Vector3(0f, 4.78f, -8.50f)) },
                { "imp_walk_atst",           (new Vector3(0f, 7.06f,  1.57f), new Vector3(0f, 10.85f, -9.20f)) },
                { "rep_walk_oneman_atst",    (new Vector3(0f, 4.57f, -0.73f), new Vector3(0f, 6.42f, -5.80f)) },
                { "imp_walk_atat",           (new Vector3(0f, 20.72f, 3.75f), new Vector3(0f, 22.99f, -3.20f)) },
                { "rep_fly_anakinstarfighter",(new Vector3(0f, 1.29f, -0.74f), new Vector3(0f, 4.24f, -10.50f)) },
                { "rep_fly_arc170fighter",   (new Vector3(0f, 2.86f,  0.05f), new Vector3(0f, 6.08f, -10.50f)) },
                { "rep_fly_gunship",         (new Vector3(0f, 5.21f,  3.55f), new Vector3(0f, 9.83f, -10.50f)) },
                { "cis_fly_droidfighter",    (new Vector3(0f, 2.20f,  0.05f), new Vector3(0f, 5.40f, -10.50f)) }
            };

        private void TryAddVehicle(
            string id, string displayName, VehicleArchetype archetype, SwbfFaction faction, string[] modelNames,
            float maxHp, float maxSpeed, float boostSpeed, float turnSpeed, float hoverHeight,
            Color boltColor, float boltSpeed, float boltLen, float boltRad, float shotDelay, float damage,
            bool hasRockets, AudioClip fireSfx, AudioClip secondarySfx, AudioClip engineSfx, AudioClip[] stepSfx)
        {
            ImportedModel model = TryLoadFirstModel(modelNames);
            if (model == null || model.RenderMesh == null) return;

            Bounds b = model.RenderMesh.bounds;
            float baseOffsetY = -b.min.y; // shifts mesh so bottom sits cleanly at local y = 0

            Vector3 seatOffset;
            Vector3[] muzzles;

            switch (archetype)
            {
                case VehicleArchetype.SpeederBike:
                {
                    bool isStap = id.IndexOf("stap", StringComparison.OrdinalIgnoreCase) >= 0;
                    seatOffset = isStap
                        ? new Vector3(0f, b.size.y * 0.72f + 0.35f, -0.35f)
                        : new Vector3(0f, b.size.y * 0.65f + 0.45f, -0.35f);
                    float gunY = isStap ? b.size.y * 0.65f : b.size.y * 0.42f;
                    muzzles = new[]
                    {
                        new Vector3(-0.18f, gunY, b.max.z + 0.25f),
                        new Vector3(0.18f, gunY, b.max.z + 0.25f)
                    };
                    break;
                }
                case VehicleArchetype.Walker:
                {
                    bool isAtrt = id.IndexOf("oneman", StringComparison.OrdinalIgnoreCase) >= 0;
                    seatOffset = isAtrt
                        ? new Vector3(0f, b.size.y + 0.15f, -0.15f)
                        : new Vector3(0f, b.size.y * 0.84f, 0.25f);
                    float gunY = isAtrt ? b.size.y * 0.62f : b.size.y * 0.72f;
                    float gunSpread = isAtrt ? 0.28f : 0.42f;
                    muzzles = new[]
                    {
                        new Vector3(-gunSpread, gunY, b.max.z + 0.35f),
                        new Vector3(gunSpread, gunY, b.max.z + 0.35f)
                    };
                    break;
                }
                case VehicleArchetype.Starfighter:
                {
                    bool isTie = id.IndexOf("tie", StringComparison.OrdinalIgnoreCase) >= 0;
                    seatOffset = isTie
                        ? new Vector3(0f, b.size.y * 0.50f, 0.25f)
                        : new Vector3(0f, b.size.y * 0.78f + 0.18f, 0.05f);
                    if (isTie)
                    {
                        muzzles = new[]
                        {
                            new Vector3(-b.extents.x * 0.88f, b.size.y * 0.72f, b.max.z + 0.2f),
                            new Vector3(b.extents.x * 0.88f, b.size.y * 0.72f, b.max.z + 0.2f),
                            new Vector3(-b.extents.x * 0.88f, b.size.y * 0.30f, b.max.z + 0.2f),
                            new Vector3(b.extents.x * 0.88f, b.size.y * 0.30f, b.max.z + 0.2f)
                        };
                    }
                    else
                    {
                        muzzles = new[]
                        {
                            new Vector3(-1.25f, b.size.y * 0.55f, b.max.z + 0.25f),
                            new Vector3(1.25f, b.size.y * 0.55f, b.max.z + 0.25f)
                        };
                    }
                    break;
                }
                default: // HoverTank
                {
                    seatOffset = new Vector3(0f, b.size.y + 0.18f, 0.15f);
                    float spread = Mathf.Clamp(b.extents.x * 0.72f, 0.75f, 2.2f);
                    muzzles = new[]
                    {
                        new Vector3(-spread, b.size.y * 0.45f, b.max.z + 0.3f),
                        new Vector3(spread, b.size.y * 0.45f, b.max.z + 0.3f)
                    };
                    break;
                }
            }

            Vector3 chaseOffset = Vector3.zero;
            bool hasBakedChase = false;
            if (BakedVehicleCameras.TryGetValue(id, out var bakedCam))
            {
                seatOffset = bakedCam.seat1P;
                chaseOffset = bakedCam.chase3P;
                hasBakedChase = true;
            }

            Vehicles.Add(new VehicleDefinition
            {
                Id = id,
                DisplayName = displayName,
                Archetype = archetype,
                Faction = faction,
                Model = model,
                MaxHealth = maxHp,
                MaxSpeed = maxSpeed,
                BoostSpeed = boostSpeed,
                TurnSpeed = turnSpeed,
                HoverHeight = hoverHeight,
                SeatLocalOffset = seatOffset,
                ChaseLocalOffset = chaseOffset,
                HasBakedChaseOffset = hasBakedChase,
                MuzzleLocalOffsets = muzzles,
                PrimaryBoltColor = boltColor,
                PrimaryBoltSpeed = boltSpeed,
                PrimaryBoltLength = boltLen,
                PrimaryBoltRadius = boltRad,
                PrimaryShotDelay = shotDelay,
                PrimaryDamage = damage,
                HasSecondaryRockets = hasRockets,
                SecondaryCooldown = 1.8f,
                PrimaryFireSound = fireSfx,
                SecondaryFireSound = secondarySfx,
                EngineLoopSound = engineSfx,
                FootstepSounds = stepSfx
            });
            _ = baseOffsetY;
        }

        public VehicleDefinition FindVehicleById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < Vehicles.Count; i++)
            {
                if (string.Equals(Vehicles[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return Vehicles[i];
            }
            return null;
        }

        /// <summary>
        /// Maps any SWBF2 map com_item_vehicle_spawn class name (including variants like
        /// imp_walk_atst_jungle, imp_walk_atst_snow, cis_walk_spider, all_walk_tauntaun, etc.)
        /// to the best matching loaded VehicleDefinition.
        /// </summary>
        public VehicleDefinition ResolveVehicleForClassName(string className, SwbfEra era)
        {
            if (Vehicles.Count == 0) return null;
            if (!string.IsNullOrWhiteSpace(className))
            {
                string lower = className.ToLowerInvariant();
                VehicleDefinition exact = FindVehicleById(lower);
                if (exact != null) return exact;

                if (lower.Contains("snowspeeder")) return FindVehicleById("all_fly_snowspeeder") ?? Vehicles[0];
                if (lower.Contains("xwing")) return FindVehicleById("all_fly_xwing") ?? FindVehicleById("all_fly_snowspeeder") ?? Vehicles[0];
                if (lower.Contains("ywing")) return FindVehicleById("all_fly_ywing") ?? FindVehicleById("all_fly_xwing") ?? Vehicles[0];
                if (lower.Contains("awing")) return FindVehicleById("all_fly_awing") ?? FindVehicleById("all_fly_xwing") ?? Vehicles[0];
                if (lower.Contains("tiebomber")) return FindVehicleById("imp_fly_tiebomber") ?? FindVehicleById("imp_fly_tiefighter") ?? Vehicles[0];
                if (lower.Contains("tieinterceptor")) return FindVehicleById("imp_fly_tieinterceptor") ?? FindVehicleById("imp_fly_tiefighter") ?? Vehicles[0];
                if (lower.Contains("tiefighter")) return FindVehicleById("imp_fly_tiefighter") ?? FindVehicleById("imp_fly_tieinterceptor") ?? Vehicles[0];
                if (lower.Contains("trooptrans") || lower.Contains("shuttle")) return FindVehicleById("imp_fly_trooptrans") ?? FindVehicleById("imp_fly_tiefighter") ?? Vehicles[0];
                if (lower.Contains("jedifighter") || lower.Contains("anakin")) return FindVehicleById("rep_fly_anakinstarfighter") ?? FindVehicleById("rep_fly_vwing") ?? Vehicles[0];
                if (lower.Contains("arc170")) return FindVehicleById("rep_fly_arc170fighter") ?? FindVehicleById("rep_fly_anakinstarfighter") ?? Vehicles[0];
                if (lower.Contains("vwing")) return FindVehicleById("rep_fly_vwing") ?? FindVehicleById("rep_fly_anakinstarfighter") ?? Vehicles[0];
                if (lower.Contains("rep_fly_gunship")) return FindVehicleById("rep_fly_gunship") ?? FindVehicleById("rep_fly_anakinstarfighter") ?? Vehicles[0];
                if (lower.Contains("tridroid")) return FindVehicleById("cis_fly_tridroidfighter") ?? FindVehicleById("cis_fly_droidfighter") ?? Vehicles[0];
                if (lower.Contains("grevious")) return FindVehicleById("cis_fly_greviousfighter") ?? FindVehicleById("cis_fly_droidfighter") ?? Vehicles[0];
                if (lower.Contains("droidgunship")) return FindVehicleById("cis_fly_droidgunship") ?? FindVehicleById("cis_fly_droidfighter") ?? Vehicles[0];
                if (lower.Contains("cis_fly_maf")) return FindVehicleById("cis_fly_maf") ?? FindVehicleById("cis_fly_droidgunship") ?? Vehicles[0];
                if (lower.Contains("droidfighter")) return FindVehicleById("cis_fly_droidfighter") ?? FindVehicleById("cis_fly_tridroidfighter") ?? Vehicles[0];
                if (lower.Contains("_fly_"))
                {
                    return (era == SwbfEra.CloneWars
                        ? (FindVehicleById("rep_fly_anakinstarfighter") ?? FindVehicleById("cis_fly_droidfighter"))
                        : (FindVehicleById("all_fly_xwing") ?? FindVehicleById("imp_fly_tiefighter"))) ?? Vehicles[0];
                }
                if (lower.Contains("barc")) return FindVehicleById("rep_hover_barcspeeder") ?? FindVehicleById("imp_hover_speederbike") ?? Vehicles[0];
                if (lower.Contains("tauntaun")) return FindVehicleById("all_walk_tauntaun") ?? FindVehicleById("imp_hover_speederbike") ?? Vehicles[0];
                if (lower.Contains("speederbike")) return FindVehicleById("imp_hover_speederbike") ?? FindVehicleById("rep_hover_barcspeeder") ?? Vehicles[0];
                if (lower.Contains("stap")) return FindVehicleById("cis_hover_stap") ?? FindVehicleById("imp_hover_speederbike") ?? Vehicles[0];
                if (lower.Contains("atat")) return FindVehicleById("imp_walk_atat") ?? FindVehicleById("imp_walk_atst") ?? Vehicles[0];
                if (lower.Contains("atte")) return FindVehicleById("rep_walk_atte") ?? FindVehicleById("rep_walk_oneman_atst") ?? Vehicles[0];
                if (lower.Contains("spider")) return FindVehicleById("cis_walk_spider") ?? FindVehicleById("imp_walk_atst") ?? Vehicles[0];
                if (lower.Contains("oneman_atst") || lower.Contains("atrt")) return FindVehicleById("rep_walk_oneman_atst") ?? FindVehicleById("imp_walk_atst") ?? Vehicles[0];
                if (lower.Contains("atst") || lower.Contains("walk_")) return FindVehicleById("imp_walk_atst") ?? FindVehicleById("rep_walk_oneman_atst") ?? Vehicles[0];
                if (lower.Contains("hailfire")) return FindVehicleById("cis_tread_hailfire") ?? FindVehicleById("cis_hover_aat") ?? Vehicles[0];
                if (lower.Contains("snail")) return FindVehicleById("cis_tread_snailtank") ?? FindVehicleById("cis_hover_aat") ?? Vehicles[0];
                if (lower.Contains("aat")) return FindVehicleById("cis_hover_aat") ?? FindVehicleById("rep_hover_fightertank") ?? Vehicles[0];
                if (lower.Contains("combatspeeder") || lower.Contains("all_hover")) return FindVehicleById("all_hover_combatspeeder") ?? FindVehicleById("rep_hover_fightertank") ?? Vehicles[0];
                if (lower.Contains("imp_hover_fightertank")) return FindVehicleById("imp_hover_fightertank") ?? FindVehicleById("rep_hover_fightertank") ?? Vehicles[0];
                if (lower.Contains("fightertank") || lower.Contains("hover_")) return FindVehicleById("rep_hover_fightertank") ?? FindVehicleById("all_hover_combatspeeder") ?? Vehicles[0];
            }
            return Vehicles[0];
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
            Vehicles.Clear();
            _factions.Clear();
            GrenadeModel = null;
            CommandPostModel = null;
            RepublicIconModel = null;
            CisIconModel = null;
            RebelIconModel = null;
            EmpireIconModel = null;
            MedicalDroidModel = null;
            AmmoDroidModel = null;
            HealthIconModel = null;
            AmmoIconModel = null;
            GonkSounds = Array.Empty<AudioClip>();
            MedicalHealSound = null;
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
