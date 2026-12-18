using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using SWBF2VR.Conquest;
using SWBF2VR.Loader;
using SWBF2VR.Vehicles;

namespace SWBF2VR.Core
{
    /// <summary>
    /// Object pool for glowing URP laser bolts, rockets, impact flashes, and thrown physical thermal detonators.
    /// </summary>
    public class BlasterBoltPool : MonoBehaviour
    {
        private sealed class ActiveBolt
        {
            public GameObject Go;
            public MeshRenderer Renderer;
            public Material Mat;
            public Vector3 Velocity;
            public Color Color;
            public float RemainingLife;
            public bool IsExplosive;
            public int OwnerTeam;
            public float Damage;
            public bool FromPlayer;
        }

        private sealed class ActiveFlash
        {
            public GameObject Go;
            public MeshRenderer Renderer;
            public Material Mat;
            public Light PointLight;
            public float Age;
            public float Duration;
            public float MaxScale;
        }

        private sealed class ActiveGrenade
        {
            public GameObject Go;
            public Rigidbody Rb;
            public MeshRenderer BlinkRenderer;
            public Material BlinkMat;
            public float FuseRemaining;
            public int OwnerTeam;
            public bool FromPlayer;
        }

        private ConquestManager _conquest;

        private readonly List<ActiveBolt> _bolts = new List<ActiveBolt>();
        private readonly List<ActiveFlash> _flashes = new List<ActiveFlash>();
        private readonly List<ActiveGrenade> _grenades = new List<ActiveGrenade>();

        private Shader _unlitShader;
        private Mesh _capsuleMesh;
        private Mesh _sphereMesh;
        private AudioClip _explosionClip;
        private AudioClip[] _explosionClips;
        private AudioClip[] _impactClips;
        private float _lastImpactSfxTime = -1f;
        private PhysicsMaterial _grenadePhysMat;

        private void Awake()
        {
            _unlitShader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");

            // Cache Unity built-in primitive meshes once
            var tmpCap = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            _capsuleMesh = tmpCap.GetComponent<MeshFilter>().sharedMesh;
            Destroy(tmpCap);

            var tmpSph = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _sphereMesh = tmpSph.GetComponent<MeshFilter>().sharedMesh;
            Destroy(tmpSph);

            _grenadePhysMat = new PhysicsMaterial("ThermalDetonatorPhys")
            {
                bounciness = 0.48f,
                dynamicFriction = 0.45f,
                staticFriction = 0.55f,
                bounceCombine = PhysicsMaterialCombine.Maximum
            };
        }

        public void SetExplosionClip(AudioClip clip)
        {
            _explosionClip = clip;
        }

        public void SetAudioClips(AudioClip fallbackExplosion, AudioClip[] explosionClips, AudioClip[] impactClips)
        {
            _explosionClip = fallbackExplosion;
            _explosionClips = explosionClips;
            _impactClips = impactClips;
        }

        public int ReflectEnemyBoltsInCone(Vector3 origin, Vector3 forward, float maxRange, float maxAngleDeg, Color flashColor)
        {
            int reflected = 0;
            float minDot = Mathf.Cos(maxAngleDeg * Mathf.Deg2Rad);
            float maxRangeSq = maxRange * maxRange;
            Vector3 fwd = forward.normalized;
            ConquestManager cm = GetConquest();

            for (int i = 0; i < _bolts.Count; i++)
            {
                ActiveBolt bolt = _bolts[i];
                if (!bolt.Go.activeSelf || bolt.OwnerTeam != 2) continue;

                Vector3 toBolt = bolt.Go.transform.position - origin;
                float dSq = toBolt.sqrMagnitude;
                if (dSq > maxRangeSq || dSq < 0.01f) continue;

                if (Vector3.Dot(fwd, toBolt.normalized) < minDot) continue;

                Vector3 returnDir = fwd;
                if (cm != null && cm.TryFindEnemyInCone(bolt.Go.transform.position, fwd, 65f, 30f, out Vector3 enemyPt))
                {
                    returnDir = (enemyPt - bolt.Go.transform.position).normalized;
                }

                float speed = Mathf.Max(115f, bolt.Velocity.magnitude * 1.15f);
                bolt.OwnerTeam = 1;
                bolt.FromPlayer = true;
                bolt.Damage = 95f;
                bolt.RemainingLife = 2.5f;
                bolt.Velocity = returnDir * speed;
                bolt.Go.transform.rotation = Quaternion.LookRotation(returnDir) * Quaternion.Euler(90f, 0f, 0f);
                SpawnImpactFlash(bolt.Go.transform.position, flashColor, 0.65f, 0.14f, withLight: false);
                reflected++;
            }

            return reflected;
        }

        public void FireBolt(Vector3 origin, Vector3 direction, WeaponDefinition weapon, int ownerTeam = 1, float damage = 35f, bool fromPlayer = true)
        {
            ActiveBolt bolt = GetInactiveBolt();
            bolt.Go.SetActive(true);
            bolt.Go.transform.position = origin;
            bolt.Go.transform.rotation = Quaternion.LookRotation(direction) * Quaternion.Euler(90f, 0f, 0f);
            bolt.Go.transform.localScale = new Vector3(weapon.BoltRadius * 2f, weapon.BoltLength * 0.5f, weapon.BoltRadius * 2f);
            bolt.Velocity = direction.normalized * weapon.BoltSpeed;
            bolt.Color = weapon.BoltColor;
            bolt.RemainingLife = weapon.IsExplosive ? 5.0f : (weapon.BoltSpeed >= 175f ? 3.8f : 2.5f);
            bolt.IsExplosive = weapon.IsExplosive;
            bolt.OwnerTeam = ownerTeam;
            bolt.Damage = damage;
            bolt.FromPlayer = fromPlayer;

            bolt.Mat.SetColor("_BaseColor", weapon.BoltColor * 2.2f);
            bolt.Mat.color = weapon.BoltColor * 2.2f;
        }

        public void SpawnImpactFlash(Vector3 pos, Color color, float maxScale, float duration, bool withLight)
        {
            ActiveFlash flash = GetInactiveFlash();
            flash.Go.SetActive(true);
            flash.Go.transform.position = pos;
            flash.Go.transform.localScale = Vector3.one * (maxScale * 0.25f);
            flash.Age = 0f;
            flash.Duration = duration;
            flash.MaxScale = maxScale;
            flash.Mat.SetColor("_BaseColor", color * 2.0f);
            flash.Mat.color = color * 2.0f;

            if (flash.PointLight != null)
            {
                flash.PointLight.enabled = withLight;
                flash.PointLight.color = color;
                flash.PointLight.intensity = maxScale > 1.5f ? 14f : 4.5f;
                flash.PointLight.range = maxScale > 1.5f ? 16f : 4.5f;
            }
        }

        public void SpawnThrownGrenade(Vector3 position, Vector3 velocity, ImportedModel grenadeModel, float fuseSeconds = 2.6f, int ownerTeam = 1, bool fromPlayer = true)
        {
            var go = new GameObject("ThermalDetonator");
            go.transform.position = position;

            var col = go.AddComponent<SphereCollider>();
            col.radius = 0.065f;
            col.sharedMaterial = _grenadePhysMat;

            var rb = go.AddComponent<Rigidbody>();
            rb.mass = 0.6f;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            rb.linearVelocity = velocity;
            rb.angularVelocity = Random.insideUnitSphere * 6f;

            if (grenadeModel != null && grenadeModel.RenderMesh != null)
            {
                var vis = new GameObject("Model");
                vis.transform.SetParent(go.transform, false);
                var mf = vis.AddComponent<MeshFilter>();
                mf.sharedMesh = grenadeModel.RenderMesh;
                var mr = vis.AddComponent<MeshRenderer>();
                mr.sharedMaterials = grenadeModel.Materials;
            }
            else
            {
                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = _sphereMesh;
                var mr = go.AddComponent<MeshRenderer>();
                Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? _unlitShader;
                mr.material = new Material(lit) { color = new Color(0.55f, 0.58f, 0.62f) };
                go.transform.localScale = Vector3.one * 0.11f;
            }

            // Blinking red LED on top of the detonator
            var led = new GameObject("BlinkLED");
            led.transform.SetParent(go.transform, false);
            led.transform.localPosition = new Vector3(0f, 0.055f, 0f);
            led.transform.localScale = Vector3.one * 0.032f;
            led.AddComponent<MeshFilter>().sharedMesh = _sphereMesh;
            var ledMr = led.AddComponent<MeshRenderer>();
            ledMr.shadowCastingMode = ShadowCastingMode.Off;
            var ledMat = new Material(_unlitShader);
            ledMat.SetColor("_BaseColor", Color.red * 2f);
            ledMr.material = ledMat;

            _grenades.Add(new ActiveGrenade
            {
                Go = go,
                Rb = rb,
                BlinkRenderer = ledMr,
                BlinkMat = ledMat,
                FuseRemaining = fuseSeconds,
                OwnerTeam = ownerTeam,
                FromPlayer = fromPlayer
            });
        }

        private void Update()
        {
            float dt = Time.deltaTime;

            // Update bolts with swept raycast collision so fast bolts never tunnel through walls
            for (int i = 0; i < _bolts.Count; i++)
            {
                ActiveBolt bolt = _bolts[i];
                if (!bolt.Go.activeSelf) continue;

                bolt.RemainingLife -= dt;
                if (bolt.RemainingLife <= 0f)
                {
                    bolt.Go.SetActive(false);
                    continue;
                }

                Vector3 pos = bolt.Go.transform.position;
                Vector3 step = bolt.Velocity * dt;
                float dist = step.magnitude;

                // Physical VR Lightsaber deflection check for incoming enemy bolts
                VRLightsaber saber = VRLightsaber.ActiveInstance;
                if (bolt.OwnerTeam == 2 && !bolt.IsExplosive && saber != null && saber.IsIgnited && dist > 0.0001f)
                {
                    Vector3 bladeA = saber.GetBladeBaseWorld();
                    Vector3 bladeB = saber.GetBladeTipWorld();
                    ClosestPointsOnSegments(pos, pos + step, bladeA, bladeB, out Vector3 onBolt, out Vector3 onBlade);
                    float r = saber.DeflectRadius;
                    if (Vector3.SqrMagnitude(onBolt - onBlade) <= r * r)
                    {
                        Vector3 inDir = step / dist;
                        Vector3 bladeDir = (bladeB - bladeA).normalized;
                        Vector3 camFwd = Camera.main != null ? Camera.main.transform.forward : -inDir;
                        Vector3 deflectDir = Vector3.ProjectOnPlane(camFwd, bladeDir).sqrMagnitude > 0.01f
                            ? camFwd.normalized
                            : (-inDir);

                        // Aim-assisted return-to-sender toward an enemy inside a 28° deflection cone
                        ConquestManager cm = GetConquest();
                        if (cm != null && cm.TryFindEnemyInCone(onBlade, deflectDir, 65f, 28f, out Vector3 targetPt))
                        {
                            deflectDir = (targetPt - onBlade).normalized;
                        }

                        float newSpeed = Mathf.Max(115f, bolt.Velocity.magnitude * 1.2f);
                        bolt.OwnerTeam = 1;
                        bolt.FromPlayer = true;
                        bolt.Damage = 110f;
                        bolt.RemainingLife = 2.5f;
                        bolt.Velocity = deflectDir * newSpeed;
                        bolt.Go.transform.position = onBlade + deflectDir * 0.28f;
                        bolt.Go.transform.rotation = Quaternion.LookRotation(deflectDir) * Quaternion.Euler(90f, 0f, 0f);

                        saber.OnBoltDeflected(onBlade, UnityEngine.XR.XRSettings.isDeviceActive);
                        continue;
                    }
                }

                if (dist > 0.0001f && Physics.Raycast(pos, step / dist, out RaycastHit hit, dist, ~0, QueryTriggerInteraction.Ignore))
                {
                    // Skip self-team hits on soldiers/player so bots & players never shoot themselves on spawn
                    SoldierBot hitBot = hit.collider.GetComponentInParent<SoldierBot>();
                    if (hitBot != null && hitBot.Team == bolt.OwnerTeam)
                    {
                        bolt.Go.transform.position = pos + step;
                        continue;
                    }

                    VRPlayerRig hitPlayer = hit.collider.GetComponentInParent<VRPlayerRig>();
                    if (hitPlayer != null && bolt.OwnerTeam == 1)
                    {
                        bolt.Go.transform.position = pos + step;
                        continue;
                    }

                    VRVehicleController hitVehicle = hit.collider.GetComponentInParent<VRVehicleController>();
                    if (hitVehicle != null && hitVehicle.IsOccupied && bolt.OwnerTeam == 1)
                    {
                        bolt.Go.transform.position = pos + step;
                        continue;
                    }

                    AIStarfighter hitFighter = hit.collider.GetComponentInParent<AIStarfighter>();
                    if (hitFighter != null && hitFighter.Team == bolt.OwnerTeam)
                    {
                        bolt.Go.transform.position = pos + step;
                        continue;
                    }

                    SpaceSubsystemTarget hitSub = hit.collider.GetComponentInParent<SpaceSubsystemTarget>();
                    if (hitSub != null && hitSub.Team == bolt.OwnerTeam)
                    {
                        bolt.Go.transform.position = pos + step;
                        continue;
                    }

                    if (bolt.IsExplosive)
                    {
                        TriggerExplosion(hit.point + hit.normal * 0.15f, bolt.OwnerTeam, bolt.FromPlayer, hitSub != null || hitFighter != null ? 18f : 7.5f, hitSub != null ? 240f : 160f);
                    }
                    else
                    {
                        if (hitBot != null)
                        {
                            hitBot.ApplyDamage(bolt.Damage, hit.point, bolt.Velocity.normalized, bolt.OwnerTeam, bolt.FromPlayer);
                        }
                        else if (hitFighter != null)
                        {
                            hitFighter.ApplyDamage(bolt.Damage, hit.point, bolt.OwnerTeam, bolt.FromPlayer);
                        }
                        else if (hitSub != null)
                        {
                            hitSub.ApplyDamage(bolt.Damage, hit.point, bolt.OwnerTeam, bolt.FromPlayer);
                        }
                        else if (hitVehicle != null)
                        {
                            hitVehicle.ApplyDamage(bolt.Damage, hit.point, bolt.OwnerTeam);
                        }
                        else if (hitPlayer != null && bolt.OwnerTeam == 2)
                        {
                            GetConquest()?.DamagePlayer(bolt.Damage);
                        }
                        SpawnImpactFlash(hit.point + hit.normal * 0.04f, bolt.Color, 0.45f, 0.12f, withLight: true);
                        if (hitBot == null && hitPlayer == null && _impactClips != null && _impactClips.Length > 0 && Time.time - _lastImpactSfxTime > 0.08f)
                        {
                            _lastImpactSfxTime = Time.time;
                            AudioClip impClip = WeaponArsenalLoader.PickRandom(_impactClips);
                            if (impClip != null)
                            {
                                PlayOneShot3D(hit.point, impClip, volume: 0.30f, minDist: 1.5f, maxDist: 32f, pitch: Random.Range(0.92f, 1.10f));
                            }
                        }
                    }
                    bolt.Go.SetActive(false);
                    continue;
                }

                bolt.Go.transform.position = pos + step;
            }

            // Update impact/explosion flashes
            for (int i = 0; i < _flashes.Count; i++)
            {
                ActiveFlash f = _flashes[i];
                if (!f.Go.activeSelf) continue;

                f.Age += dt;
                if (f.Age >= f.Duration)
                {
                    f.Go.SetActive(false);
                    continue;
                }

                float t = f.Age / f.Duration;
                float scale = Mathf.Lerp(f.MaxScale * 0.25f, f.MaxScale, Mathf.Sqrt(t)) * (1f - t * 0.55f);
                f.Go.transform.localScale = Vector3.one * Mathf.Max(0.02f, scale);
                if (f.PointLight != null && f.PointLight.enabled)
                {
                    f.PointLight.intensity = Mathf.Lerp(f.MaxScale > 1.5f ? 14f : 4.5f, 0f, t);
                }
            }

            // Update thrown thermal detonators
            for (int i = _grenades.Count - 1; i >= 0; i--)
            {
                ActiveGrenade g = _grenades[i];
                g.FuseRemaining -= dt;

                // Faster blink as detonation approaches
                float blinkFreq = Mathf.Lerp(18f, 4f, Mathf.Clamp01(g.FuseRemaining / 2.6f));
                bool lit = Mathf.Sin(Time.time * blinkFreq * Mathf.PI) > 0f;
                if (g.BlinkRenderer != null) g.BlinkRenderer.enabled = lit;

                if (g.FuseRemaining <= 0f)
                {
                    Vector3 boomPos = g.Go.transform.position;
                    TriggerExplosion(boomPos, g.OwnerTeam, g.FromPlayer, 8.0f, 175f);
                    if (g.BlinkMat != null) Destroy(g.BlinkMat);
                    Destroy(g.Go);
                    _grenades.RemoveAt(i);
                }
            }
        }

        private ConquestManager GetConquest()
        {
            if (_conquest == null) _conquest = FindFirstObjectByType<ConquestManager>();
            return _conquest;
        }

        private static void ClosestPointsOnSegments(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2, out Vector3 c1, out Vector3 c2)
        {
            Vector3 d1 = q1 - p1;
            Vector3 d2 = q2 - p2;
            Vector3 r = p1 - p2;
            float a = Vector3.Dot(d1, d1);
            float e = Vector3.Dot(d2, d2);
            float f = Vector3.Dot(d2, r);
            float s, t;

            if (a <= 1e-6f && e <= 1e-6f)
            {
                c1 = p1;
                c2 = p2;
                return;
            }
            if (a <= 1e-6f)
            {
                s = 0f;
                t = Mathf.Clamp01(f / e);
            }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e <= 1e-6f)
                {
                    t = 0f;
                    s = Mathf.Clamp01(-c / a);
                }
                else
                {
                    float b = Vector3.Dot(d1, d2);
                    float denom = a * e - b * b;
                    s = denom != 0f ? Mathf.Clamp01((b * f - c * e) / denom) : 0f;
                    t = (b * s + f) / e;
                    if (t < 0f)
                    {
                        t = 0f;
                        s = Mathf.Clamp01(-c / a);
                    }
                    else if (t > 1f)
                    {
                        t = 1f;
                        s = Mathf.Clamp01((b - c) / a);
                    }
                }
            }

            c1 = p1 + d1 * s;
            c2 = p2 + d2 * t;
        }

        public void TriggerExplosion(Vector3 pos, int ownerTeam, bool fromPlayer, float radius, float maxDamage)
        {
            SpawnImpactFlash(pos, new Color(1.0f, 0.52f, 0.12f), 5.2f, 0.48f, withLight: true);
            SpawnImpactFlash(pos, new Color(1.0f, 0.92f, 0.65f), 2.8f, 0.25f, withLight: false);

            // Radial splash damage to enemy bots, vehicles, AI starfighters & capital ship subsystems
            Collider[] hits = Physics.OverlapSphere(pos, radius, ~0, QueryTriggerInteraction.Ignore);
            var damagedBots = new HashSet<SoldierBot>();
            var damagedVehicles = new HashSet<VRVehicleController>();
            var damagedFighters = new HashSet<AIStarfighter>();
            var damagedSubs = new HashSet<SpaceSubsystemTarget>();
            for (int i = 0; i < hits.Length; i++)
            {
                SoldierBot bot = hits[i].GetComponentInParent<SoldierBot>();
                if (bot != null && bot.IsAlive && bot.Team != ownerTeam && damagedBots.Add(bot))
                {
                    float d = Vector3.Distance(pos, bot.GetTargetAimPoint());
                    float falloff = Mathf.Clamp01(1f - (d / radius));
                    float dmg = maxDamage * Mathf.Lerp(0.25f, 1f, falloff);
                    Vector3 dir = (bot.transform.position - pos).normalized;
                    bot.ApplyDamage(dmg, bot.transform.position + Vector3.up * 0.9f, dir, ownerTeam, fromPlayer);
                    continue;
                }

                AIStarfighter fighter = hits[i].GetComponentInParent<AIStarfighter>();
                if (fighter != null && fighter.IsAlive && fighter.Team != ownerTeam && damagedFighters.Add(fighter))
                {
                    fighter.ApplyDamage(maxDamage, fighter.transform.position, ownerTeam, fromPlayer);
                    continue;
                }

                SpaceSubsystemTarget sub = hits[i].GetComponentInParent<SpaceSubsystemTarget>();
                if (sub != null && !sub.IsDestroyed && sub.Team != ownerTeam && damagedSubs.Add(sub))
                {
                    sub.ApplyDamage(maxDamage, pos, ownerTeam, fromPlayer);
                    continue;
                }

                VRVehicleController veh = hits[i].GetComponentInParent<VRVehicleController>();
                if (veh != null && veh.IsAlive && damagedVehicles.Add(veh))
                {
                    if (veh.IsOccupied && ownerTeam == 1) continue;
                    float d = Vector3.Distance(pos, veh.transform.position);
                    float falloff = Mathf.Clamp01(1f - (d / radius));
                    veh.ApplyDamage(maxDamage * Mathf.Lerp(0.35f, 1f, falloff), veh.transform.position, ownerTeam);
                }
            }

            // Enemy rocket splash damage to VR player (capped at survivable 38 dmg)
            if (ownerTeam == 2)
            {
                ConquestManager cm = GetConquest();
                if (cm != null && cm.PlayerRig != null)
                {
                    float playerDist = Vector3.Distance(pos, cm.PlayerRig.transform.position + Vector3.up * 0.9f);
                    if (playerDist < radius)
                    {
                        float pFalloff = Mathf.Clamp01(1f - (playerDist / radius));
                        cm.DamagePlayer(38f * Mathf.Lerp(0.25f, 1f, pFalloff));
                    }
                }
            }

            AudioClip boomClip = WeaponArsenalLoader.PickRandom(_explosionClips, _explosionClip);
            if (boomClip != null)
            {
                PlayOneShot3D(pos, boomClip, volume: 0.95f, minDist: 4f, maxDist: 95f, pitch: Random.Range(0.92f, 1.08f));
            }
        }

        public static void PlayOneShot3D(Vector3 pos, AudioClip clip, float volume = 0.8f, float minDist = 1.5f, float maxDist = 55f, float pitch = 1f)
        {
            if (clip == null) return;
            var audioGo = new GameObject("OneShot3DAudio");
            audioGo.transform.position = pos;
            var src = audioGo.AddComponent<AudioSource>();
            src.clip = clip;
            src.volume = volume;
            src.pitch = pitch;
            src.spatialBlend = 1f;
            src.minDistance = minDist;
            src.maxDistance = maxDist;
            src.rolloffMode = AudioRolloffMode.Logarithmic;
            src.Play();
            Destroy(audioGo, clip.length / Mathf.Max(0.25f, pitch) + 0.1f);
        }

        private ActiveBolt GetInactiveBolt()
        {
            for (int i = 0; i < _bolts.Count; i++)
            {
                if (!_bolts[i].Go.activeSelf) return _bolts[i];
            }

            var go = new GameObject($"BlasterBolt_{_bolts.Count}");
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = _capsuleMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            var mat = new Material(_unlitShader);
            mr.material = mat;

            var bolt = new ActiveBolt { Go = go, Renderer = mr, Mat = mat };
            _bolts.Add(bolt);
            return bolt;
        }

        private ActiveFlash GetInactiveFlash()
        {
            for (int i = 0; i < _flashes.Count; i++)
            {
                if (!_flashes[i].Go.activeSelf) return _flashes[i];
            }

            var go = new GameObject($"ImpactFlash_{_flashes.Count}");
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = _sphereMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            var mat = new Material(_unlitShader);
            mr.material = mat;

            var light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.shadows = LightShadows.None;
            light.enabled = false;

            var flash = new ActiveFlash { Go = go, Renderer = mr, Mat = mat, PointLight = light };
            _flashes.Add(flash);
            return flash;
        }
    }
}
