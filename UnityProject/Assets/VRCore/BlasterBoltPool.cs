using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using SWBF2VR.Conquest;
using SWBF2VR.Loader;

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

        public void FireBolt(Vector3 origin, Vector3 direction, WeaponDefinition weapon, int ownerTeam = 1, float damage = 35f, bool fromPlayer = true)
        {
            ActiveBolt bolt = GetInactiveBolt();
            bolt.Go.SetActive(true);
            bolt.Go.transform.position = origin;
            bolt.Go.transform.rotation = Quaternion.LookRotation(direction) * Quaternion.Euler(90f, 0f, 0f);
            bolt.Go.transform.localScale = new Vector3(weapon.BoltRadius * 2f, weapon.BoltLength * 0.5f, weapon.BoltRadius * 2f);
            bolt.Velocity = direction.normalized * weapon.BoltSpeed;
            bolt.Color = weapon.BoltColor;
            bolt.RemainingLife = weapon.IsExplosive ? 4.5f : 2.5f;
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

                    if (bolt.IsExplosive)
                    {
                        TriggerExplosion(hit.point + hit.normal * 0.15f, bolt.OwnerTeam, bolt.FromPlayer, 7.5f, 160f);
                    }
                    else
                    {
                        if (hitBot != null)
                        {
                            hitBot.ApplyDamage(bolt.Damage, hit.point, bolt.Velocity.normalized, bolt.OwnerTeam, bolt.FromPlayer);
                        }
                        else if (hitPlayer != null && bolt.OwnerTeam == 2)
                        {
                            GetConquest()?.DamagePlayer(bolt.Damage);
                        }
                        SpawnImpactFlash(hit.point + hit.normal * 0.04f, bolt.Color, 0.45f, 0.12f, withLight: true);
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

        private void TriggerExplosion(Vector3 pos, int ownerTeam, bool fromPlayer, float radius, float maxDamage)
        {
            SpawnImpactFlash(pos, new Color(1.0f, 0.52f, 0.12f), 5.2f, 0.48f, withLight: true);
            SpawnImpactFlash(pos, new Color(1.0f, 0.92f, 0.65f), 2.8f, 0.25f, withLight: false);

            // Radial splash damage to enemy bots
            Collider[] hits = Physics.OverlapSphere(pos, radius, ~0, QueryTriggerInteraction.Ignore);
            var damagedBots = new HashSet<SoldierBot>();
            for (int i = 0; i < hits.Length; i++)
            {
                SoldierBot bot = hits[i].GetComponentInParent<SoldierBot>();
                if (bot == null || !bot.IsAlive || bot.Team == ownerTeam || !damagedBots.Add(bot)) continue;

                float d = Vector3.Distance(pos, bot.GetTargetAimPoint());
                float falloff = Mathf.Clamp01(1f - (d / radius));
                float dmg = maxDamage * Mathf.Lerp(0.25f, 1f, falloff);
                Vector3 dir = (bot.transform.position - pos).normalized;
                bot.ApplyDamage(dmg, bot.transform.position + Vector3.up * 0.9f, dir, ownerTeam, fromPlayer);
            }

            if (_explosionClip != null)
            {
                PlayOneShot3D(pos, _explosionClip, volume: 0.95f, minDist: 4f, maxDist: 90f);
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
